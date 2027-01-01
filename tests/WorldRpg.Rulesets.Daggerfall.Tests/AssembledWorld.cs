using System.Numerics;
using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Loading;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.Presentation;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Travel;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// The composed catalog over the shipped content: every place assembled from its blocks when first needed.
/// Sessions over it start a new game in Privateer's Hold and reach the rest of the world from there.
/// </summary>
internal sealed class AssembledWorld
{
    internal DaggerfallDefinitions Definitions { get; }
    internal DaggerfallSiteProfile Source { get; }
    internal DaggerfallSiteProfiles Profiles { get; }
    internal ResolvedCompositionIdentity Identity { get; }
    internal DaggerfallSkyMedia Sky { get; }
    /// <summary>The block facts quest Places select buildings, dungeons and markers from, as the product admits them.</summary>
    internal DaggerfallBlocksSnapshot Blocks { get; }
    /// <summary>The per-block publication every assembled profile is built from.</summary>
    internal DaggerfallWorldBlocks WorldBlocks { get; }
    /// <summary>The shipped bundle's content packs, the quest corpora among them.</summary>
    internal IReadOnlyList<ContentPack> ContentPacks { get; }

    /// <summary>The world over the shipped definitions, or over definitions a test has added its own quest sources to.</summary>
    internal AssembledWorld(DaggerfallDefinitions? definitions = null)
    {
        Definitions = definitions ?? TestPayload.Definitions;
        string root = TestData.RepositoryRoot;
        ProductContent full = FullContent(root);
        DaggerfallWorldMedia media = DaggerfallWorldMedia.Read(TestSessions.Data(full));
        Lazy<DaggerfallProductMedia> product = new(() => DaggerfallSiteContent.ReadProductMedia(TestSessions.Data(full), media, Definitions));
        Lazy<IReadOnlyDictionary<string, DaggerfallWorldMesh>> meshes = new(() => DaggerfallLocationAssembly.ReadMeshIndex(TestSessions.Data(full), media));
        WorldBlocks = new DaggerfallWorldBlocks(TestSessions.Data(full), WorldVariants(full, Definitions));
        DaggerfallLocationAssembly assembly = new(Definitions, WorldBlocks, () => product.Value, () => meshes.Value);
        Profiles = DaggerfallSiteProfiles.Resolve(assembly, null);
        Source = Profiles.Require(DaggerfallWorldProfileIds.Dungeon(PrivateersHold));
        ResolvedGameComposition composition = TestSessions.Resolve(full, new GameBundleId("daggerfall.classic")).RequireComposition();
        Identity = composition.Identity;
        ContentPacks = [.. composition.ContentPacks];
        Sky = DaggerfallSkyMedia.Read(TestSessions.Data(full));
        Blocks = DaggerfallBlocksContent.Read(TestContentFiles.ReadCopy(Path.Combine(root, "content/worldrpg/payloads/daggerfall.blocks.json")));
    }

    /// <summary>The location of Privateer's Hold's region nearest it, other than the Hold, that the catalog places.</summary>
    internal DaggerfallSiteRecord Nearby(Func<DaggerfallSiteRecord, bool> wanted)
    {
        DaggerfallSiteRecord origin = Definitions.Locations.Records.Single(record => record.Id == PrivateersHold);
        return Definitions.Locations.Records
            .Where(record => record.Region == PrivateersHold.Region && record.Id != PrivateersHold && record.Climate is not null)
            .OrderBy(record => Math.Abs(record.MapPixelX - origin.MapPixelX) + Math.Abs(record.MapPixelY - origin.MapPixelY))
            .First(record => Profiles.Contains(DaggerfallWorldProfileIds.Exterior(record.Id)) && wanted(record));
    }

    /// <summary>
    /// A new game in Privateer's Hold, walked out through its exit onto its assembled exterior: with no
    /// entrance to return through, the player lands in front of the island's dungeon entrance.
    /// </summary>
    /// <param name="variant">A location variant of <paramref name="destination"/> the run may draw, so its content is admitted too.</param>
    internal AssembledWorldRun Start(DaggerfallSiteId destination, DaggerfallSiteBuildingId? building = null, bool loadingScreen = false,
        IRandomService? random = null, string? variant = null) =>
        LeaveHold(new(this, (RulesetSavePayload?)null, destination, building, loadingScreen, random, variant));

    /// <summary>
    /// <see cref="Start(DaggerfallSiteId, DaggerfallSiteBuildingId?)"/> over the real Engine content, spatial, graphics and
    /// world origin services of <paramref name="engine"/>, whose host admits <paramref name="files"/> from
    /// <see cref="AssembledWorldRun.EngineContent"/>.
    /// </summary>
    /// <param name="seed">The game's seed, for rolls spread by it (<see cref="SeededRandom"/>); null for the highest of every roll.</param>
    internal AssembledWorldRun Start(IEngineContext engine, IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files, ulong? seed = null) =>
        LeaveHold(new(this, engine, files, seed: seed));

    /// <summary>A new game over the real Engine services of <paramref name="engine"/>, still in Privateer's Hold.</summary>
    /// <param name="seed">The game's seed, for rolls spread by it (<see cref="SeededRandom"/>); null for the highest of every roll.</param>
    internal AssembledWorldRun StartInHold(IEngineContext engine, IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files, ulong? seed = null) =>
        new(this, engine, files, seed: seed);

    private AssembledWorldRun LeaveHold(AssembledWorldRun run)
    {
        (DaggerfallSitePortal Portal, DurableIdentityReference _, EntityId Entity) exit = Assert.Single(run.Session.Sites.Projection.Portals.All);
        run.Use(exit.Portal, exit.Entity);
        run.FinishLoading();
        DaggerfallWorldProfileKey island = DaggerfallWorldProfileIds.Exterior(PrivateersHold);
        Assert.Equal(island, run.Session.Sites.ActiveProfile);
        DaggerfallSiteAnchor landing = Profiles.Require(island).RequireAnchor(DaggerfallLocationAssembly.DungeonEntranceAnchor);
        // The player stands on the ground at the landing: over it, and raised onto real collision when there is some.
        WorldPoint stood = run.Session.Exterior.ExteriorSitePosition(run.Session.State.PlayerControl.Position!.Value);
        Assert.True(Vector2.Distance(new(landing.Position.X, landing.Position.Z), new(stood.X, stood.Z)) < 1e-2F, $"{landing.Position} vs {stood}");
        Assert.True(stood.Y > landing.Position.Y - 1e-2F, $"{landing.Position} vs {stood}");
        return run;
    }

    internal AssembledWorldRun Restore(RulesetSavePayload save, DaggerfallSiteId destination, DaggerfallSiteBuildingId? building = null,
        string? variant = null) =>
        new(this, save, destination, building, variant: variant);

    /// <summary>A save restored over the real Engine services of <paramref name="engine"/>, as loading it in the running product does.</summary>
    /// <param name="seed">The seed the saved game was started with, whose rolls go on; null for the highest of every roll.</param>
    internal AssembledWorldRun Restore(IEngineContext engine, IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files, RulesetSavePayload save,
        ulong? seed = null) =>
        new(this, engine, files, save, seed);

    /// <summary>Every assembled exterior an exterior window centred on <paramref name="site"/> streams, a step across its map pixel's edge included.</summary>
    internal IEnumerable<DaggerfallSiteProfile> NearbyExteriors(DaggerfallSiteId site)
    {
        foreach (DaggerfallWorldProfileKey key in TestSessions.NearbyExteriorKeys(site))
            if (Profiles.TryGet(key, out DaggerfallSiteProfile exterior)) yield return exterior;
    }
}

/// <summary>One session over content admitting every place the journey and its window reach.</summary>
internal sealed class AssembledWorldRun : IDisposable
{
    private readonly PerceptionFake _perception = PerceptionFake.Create();
    private readonly AssembledWorld _world;
    private ulong _step;

    internal AssembledWorldRun(AssembledWorld world, RulesetSavePayload? save, DaggerfallSiteId destination, DaggerfallSiteBuildingId? building,
        bool loadingScreen = false, IRandomService? random = null, string? variant = null)
    {
        _world = world;
        List<string> releases = [];
        ContentFake content = Content(world, destination, building, releases, variant);
        Spatial = SpatialFake.Create(releases);
        // The player stays where a test places them, so a door is used from where they stood.
        Spatial.KeepPosition = true;
        Appearance = new AppearanceFake(releases);
        EngineContextFake engine = EngineContextFake.Create(content, Spatial.Service,
            Appearance, _perception.Service, random: random ?? LodgingRandom.Create());
        // A run with a loading screen stages the player's slow world changes on it, as the host's does.
        Loading = loadingScreen ? new LoadingScreen() : null;
        Scripted = engine;
        DaggerfallSessionComposition composition = new(world.Definitions, world.Source, DaggerfallTuning.Defaults, world.Identity)
            { Profiles = world.Profiles, Sky = world.Sky, Blocks = world.Blocks, Loading = Loading };
        Session = save is null ? DaggerfallSession.StartNew(engine.Context, composition) : DaggerfallSession.Restore(engine.Context, composition, save);
    }

    /// <summary>The scripted Engine context of a run over fakes: what the session published.</summary>
    internal EngineContextFake? Scripted { get; }

    /// <summary>The <c>loading</c> field of the session's last snapshot, decoded; null when it showed no loading screen.</summary>
    internal IReadOnlyDictionary<string, object?>? PublishedLoading() =>
        (IReadOnlyDictionary<string, object?>?)((IReadOnlyDictionary<string, object?>)Scripted!.Published()!)["loading"];

    /// <summary>The loading screen this run's session stages slow work on, or null when it runs that work at once.</summary>
    internal LoadingScreen? Loading { get; }

    /// <summary>Gives staged work the updates it runs on, as the host does, until the loading screen clears.</summary>
    internal void FinishLoading()
    {
        for (int update = 0; update < 10 && Loading is { IsOpen: true }; update++) Step();
        Assert.False(Loading?.IsOpen ?? false);
    }

    /// <summary>A new game over a real Engine's content, spatial, graphics and world origin; only perception stays scripted.</summary>
    internal AssembledWorldRun(AssembledWorld world, IEngineContext real, IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files,
        RulesetSavePayload? save = null, ulong? seed = null)
    {
        _world = world;
        Graphics = new EngineGraphicsOutsideUpdate(real.Graphics);
        EngineContextFake engine = EngineContextFake.Create(real.Content, real.Spatial, Graphics, _perception.Service,
            random: seed is null ? LodgingRandom.Create() : SeededRandom.Create(), worldOrigin: real.WorldOrigin, crowd: real.Crowd);
        engine.UseAuthoredContent(real.AuthoredContent);
        // The sky's part of the data container is served over the Engine's own content, so its graphics opens live references.
        ProductContent sky = new(new[] { new ProductContentFile(System.Text.Encoding.UTF8.GetBytes(DaggerfallSkyMedia.ManifestPath),
                files[DaggerfallSkyMedia.ManifestPath]) },
            EngineBundleContent.Create(real.Content, DaggerfallData.DataContainerName, DaggerfallSkyMedia.LogicalRoot, files));
        DaggerfallSessionComposition composition = new(world.Definitions, world.Source, DaggerfallTuning.Defaults, world.Identity)
            { Profiles = world.Profiles, Sky = DaggerfallSkyMedia.Read(TestSessions.Data(sky)), Blocks = world.Blocks, GameSeed = seed ?? 0 };
        Session = save is null ? DaggerfallSession.StartNew(engine.Context, composition) : DaggerfallSession.Restore(engine.Context, composition, save);
        Engine = engine;
    }

    /// <summary>The scripted remainder of the Engine context a run over a real Engine draws through.</summary>
    internal EngineContextFake Engine { get; } = null!;

    /// <summary>
    /// The content files a run reaching <paramref name="destination"/> (and <paramref name="building"/>) opens, with the
    /// bytes a real Engine host is given for each: the checkout's file, or the bytes the test content already holds. The
    /// sky's bundle files are admitted under their content root.
    /// </summary>
    internal static Dictionary<string, ReadOnlyMemory<byte>> EngineContent(AssembledWorld world, DaggerfallSiteId destination,
        DaggerfallSiteBuildingId? building = null)
    {
        string root = Path.Combine(TestData.RepositoryRoot, "content");
        Dictionary<string, ReadOnlyMemory<byte>> files = new(StringComparer.Ordinal);
        foreach ((string path, byte[] bytes) in ContentPaths(world, destination, building)) files.Add(path, bytes);
        files[DaggerfallSkyMedia.ManifestPath] = TestContentFiles.ReadCopy(Path.Combine(root, DaggerfallSkyMedia.ManifestPath));
        foreach (string file in TestContentFiles.AllFiles(Path.Combine(root, DaggerfallSkyMedia.LogicalRoot)))
            files[Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/')] = TestContentFiles.ReadCopy(file);
        return files;
    }

    private static IEnumerable<(string Path, byte[] Bytes)> ContentPaths(AssembledWorld world, DaggerfallSiteId destination,
        DaggerfallSiteBuildingId? building)
    {
        ContentFake content = Content(world, destination, building, []);
        // The scripted graphics never opens the door, gate and action models a real Engine draws.
        foreach (DaggerfallSiteProfile profile in Profiles(world, destination, building))
        {
            foreach (DaggerfallRdbDoorDefinition door in profile.Doors)
                if (door.Visual is { } visual) content.Add(visual.Path, visual.Sha256);
            foreach (DaggerfallCityGateDefinition gate in profile.CityGates)
            {
                content.Add(gate.Open.Visual.Path, gate.Open.Visual.Sha256);
                content.Add(gate.Closed.Visual.Path, gate.Closed.Visual.Sha256);
            }
            foreach (DaggerfallDungeonActionModelDefinition model in profile.DungeonActionModels)
                content.Add(model.Visual.Path, model.Visual.Sha256);
        }
        foreach (DaggerfallMissileVisual visual in world.Source.ClassicPresentation.WorldVisuals)
        {
            content.Add(visual.Path, visual.Sha256);
            foreach (DaggerfallMissileTextureBinding texture in visual.Textures) content.Add(texture.TexturePath, texture.TextureSha256);
        }
        foreach (string path in content.Paths.Order(StringComparer.Ordinal))
            yield return (path, content.Body(path) ?? TestContentFiles.ReadCopy(Path.Combine(TestData.RepositoryRoot, "content", path)));
    }

    private static ContentFake Content(AssembledWorld world, DaggerfallSiteId destination, DaggerfallSiteBuildingId? building, List<string> releases,
        string? variant = null)
    {
        ContentFake content = new(releases);
        PopulateContent(content, world.Source);
        foreach (DaggerfallSiteProfile profile in Profiles(world, destination, building)) Admit(content, profile);
        if (variant is not null)
            Admit(content, world.Profiles.ForSession([new(destination.Region, destination.Index, variant)]).Require(DaggerfallWorldProfileIds.Exterior(destination)));
        return content;
    }

    /// <summary>
    /// The profiles a run admits: each location's exterior and dungeon and every exterior its window streams, including
    /// the cells a step across its own map pixel's edge brings in, and the entered building's interior.
    /// </summary>
    private static IEnumerable<DaggerfallSiteProfile> Profiles(AssembledWorld world, DaggerfallSiteId destination, DaggerfallSiteBuildingId? building)
    {
        foreach (DaggerfallSiteId site in new[] { PrivateersHold, destination }.Distinct())
        {
            foreach (DaggerfallSiteProfile exterior in world.NearbyExteriors(site)) yield return exterior;
            if (world.Profiles.TryGet(DaggerfallWorldProfileIds.Dungeon(site), out DaggerfallSiteProfile dungeon)) yield return dungeon;
        }
        if (building is { } entered) yield return world.Profiles.Require(DaggerfallWorldProfileIds.Interior(destination, entered));
    }

    internal DaggerfallSession Session { get; }

    /// <summary>The Engine's graphics a run over a real Engine draws through, absent from a scripted run.</summary>
    internal EngineGraphicsOutsideUpdate Graphics { get; } = null!;

    /// <summary>The scripted spatial service, absent from a run over a real Engine.</summary>
    internal SpatialFake Spatial { get; } = null!;
    /// <summary>The scripted graphics of a run over fakes: what it published, overlay sets included.</summary>
    internal AppearanceFake Appearance { get; } = null!;

    /// <summary>One admitted update with no input.</summary>
    internal void Step()
    {
        // While work is staged the host gives the update to the loading screen, not the session.
        if (Loading is { } loading)
        {
            bool wasOpen = loading.IsOpen;
            if (loading.Update())
            {
                Session.PublishLoading();
                return;
            }
            if (wasOpen) Session.PublishLoading();
        }
        Session.Update(new ProductUpdate(OuterUpdate(++_step), []));
    }

    /// <summary>What an actor is doing at the last step.</summary>
    internal ActorActivity Doing(ActorState actor) => actor.Activity.At(OuterUpdate(_step).Generation, _step);

    /// <summary>One update that admits no simulation step, as held time gives: the session publishes and plays nothing.</summary>
    internal void Hold() => Session.Update(new ProductUpdate(OuterUpdate(_step) with { AdmittedStepCount = 0 }, []));

    /// <summary>
    /// Crouches or stands the player for the next use: over a real Engine a tap of the crouch key toggles the body, over
    /// the scripted spatial service the stance is handed to it.
    /// </summary>
    internal void Crouch(bool crouched = true)
    {
        if (Spatial is not null) { Session.Crouch(crouched); return; }
        if ((Session.State.PlayerControl.Motion.Stance == CharacterStance.Crouched) == crouched) return;
        Session.Update(new ProductUpdate(OuterUpdate(++_step), [Input(InputEventKind.Key, InputEdge.Pressed, keyboard: KeyboardControl.ControlLeft),
            Input(InputEventKind.Key, InputEdge.Released, keyboard: KeyboardControl.ControlLeft)]));
        Step();
        Assert.Equal(crouched ? CharacterStance.Crouched : CharacterStance.Standing, Session.State.PlayerControl.Motion.Stance);
    }

    internal void ContinueGreeting()
    {
        var prompt = Session.DungeonText.Projection;
        Assert.NotNull(prompt);
        Submit(new { action = "dungeon-text-close", item = prompt.ActionId, revision = prompt.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture) });
    }

    /// <summary>Advances the session's calendar to the next whole <paramref name="hour"/>.</summary>
    internal void AdvanceToHour(int hour)
    {
        DaggerfallCalendarSave now = DaggerfallSavePayload.Read(Session.CaptureSave()).Calendar;
        long seconds = ((((hour - now.Hour) % 24) + 24) % 24 * 3600L) - (now.Minute * 60L) - now.Second;
        if (seconds <= 0) seconds += 24 * 3600L;
        Session.AdvanceElapsedTime(seconds);
        Assert.Equal(hour, DaggerfallSavePayload.Read(Session.CaptureSave()).Calendar.Hour);
    }

    /// <summary>Walks forward for <paramref name="steps"/> admitted updates, holding the forward key and releasing it after.</summary>
    internal void Walk(int steps)
    {
        Session.Update(new ProductUpdate(OuterUpdate(++_step), [Input(InputEventKind.Key, InputEdge.Pressed, keyboard: KeyboardControl.KeyW)]));
        for (int step = 1; step < steps; step++) Step();
        Session.Update(new ProductUpdate(OuterUpdate(++_step), [Input(InputEventKind.Key, InputEdge.Released, keyboard: KeyboardControl.KeyW)]));
    }

    /// <summary>
    /// Walks to within <paramref name="within"/> of <paramref name="target"/> (live coordinates) with the forward key held,
    /// turning towards it on every update as a player steers with the mouse. Collision, ground and slopes are the Engine's.
    /// Returns whether the player got there within <paramref name="maximumSteps"/> admitted updates.
    /// </summary>
    internal bool WalkTo(Vector3 target, float within, int maximumSteps)
    {
        bool arrived = false;
        for (int step = 0; step < maximumSteps; step++)
        {
            Vector3 here = Session.State.PlayerControl.Position!.Value.ToVector();
            Vector2 offset = new(target.X - here.X, target.Z - here.Z);
            if (offset.Length() <= within)
            {
                arrived = true;
                break;
            }
            Session.State.PlayerControl.YawRadians = WorldRpg.Kit.Actors.ActorHeading.Yaw(new Vector3(offset.X, 0F, offset.Y));
            Session.Update(new ProductUpdate(OuterUpdate(++_step), step == 0
                ? [Input(InputEventKind.Key, InputEdge.Pressed, keyboard: KeyboardControl.KeyW)] : []));
        }
        Session.Update(new ProductUpdate(OuterUpdate(++_step), [Input(InputEventKind.Key, InputEdge.Released, keyboard: KeyboardControl.KeyW)]));
        return arrived;
    }

    /// <summary>
    /// Walks to <paramref name="target"/> as <see cref="WalkTo"/> does, and when a wall stops the player short, looks along
    /// it with the Engine's rays for the nearest opening at least two metres wide, walks through it and carries on, as a
    /// player finding the gate in a wall would. Returns whether the player got there within <paramref name="detours"/> openings.
    /// </summary>
    internal bool WalkAround(Vector3 target, float within, int detours = 4)
    {
        for (int detour = 0; ; detour++)
        {
            if (WalkTo(target, within, 60 * 120)) return true;
            if (detour == detours) return false;
            Vector3 here = Session.State.PlayerControl.Position!.Value.ToVector();
            Vector3 ahead = Vector3.Normalize(new Vector3(target.X - here.X, 0F, target.Z - here.Z));
            // Scan along the wall, not perpendicular to an oblique destination bearing: the latter
            // can put a probe behind the wall and mistake that clear ray for an opening.
            SpatialHit wall = Session.Spatial.CastRay(here, ahead, 3F);
            Vector3 normal = new(wall.Normal.X, 0F, wall.Normal.Z);
            if (wall.Present && normal.LengthSquared() > .5F) ahead = -Vector3.Normalize(normal);
            Vector3 along = new(-ahead.Z, 0F, ahead.X);
            float? opening = null;
            for (int offset = 1; offset <= 80 && opening is null; offset++)
                foreach (int side in new[] { 1, -1 })
                    if (Clear(here + (along * (side * offset)), ahead) && Clear(here + (along * (side * (offset + 1))), ahead)
                        && Clear(here + (along * (side * (offset + 2))), ahead))
                    {
                        opening = side * (offset + 1);
                        break;
                    }
            if (opening is not float sideways) return false;
            Vector3 gate = here + (along * sideways);
            if (!WalkTo(gate, .3F, 60 * 60) || !WalkTo(gate + (ahead * 4F), .3F, 60 * 30)) return false;
        }

        bool Clear(Vector3 from, Vector3 direction) => !Session.Spatial.CastRay(from, direction, 3F).Present;
    }

    /// <summary>
    /// Uses a portal from wherever the player stands, turning to face its door but not moving: a use from out of reach
    /// is refused as it is in play. Returns where the player stood (in the active frame's profile coordinates when outside).
    /// </summary>
    internal WorldPoint UseFromWhereStanding(DaggerfallSitePortal portal, EntityId entity)
    {
        Vector3 eye = Session.State.PlayerControl.Position!.Value.ToVector();
        Vector3 toDoor = portal.Position.ToVector() - eye;
        Session.State.PlayerControl.YawRadians = WorldRpg.Kit.Actors.ActorHeading.Yaw(toDoor with { Y = 0F });
        Session.State.PlayerControl.PitchRadians = 0F;
        return UseFromHere(entity);
    }

    /// <summary>Makes the journey: the party is put on the map at the destination and enters it, arriving.</summary>
    internal void Travel(DaggerfallSiteRecord destination)
    {
        AcceptJourney(destination);
        FinishLoading();
        Assert.False(Session.Expedition.Open);
    }

    /// <summary>
    /// Discovers the destination and enters it from the expedition map, the party already standing on its pixel: the walk
    /// there is the expedition's own tests', and here only the arrival matters.
    /// </summary>
    internal void AcceptJourney(DaggerfallSiteRecord destination)
    {
        Session.Site.Discover(destination.Id);
        Enter(destination.MapPixelX, destination.MapPixelY);
    }

    /// <summary>Enters the country at a map pixel from the expedition map, the party already standing on it.</summary>
    internal void Enter(int mapPixelX, int mapPixelY)
    {
        Session.Expedition.Begin(new(mapPixelX, mapPixelY), aboardOwnShip: false);
        Submit(new { action = "expedition-enter" });
    }

    /// <summary>Every observer sees every target it asks about, as creatures beside the player in open ground do.</summary>
    internal void SeeEverything() =>
        _perception.Responder = request => Receipt([.. request.Observers.ToArray().SelectMany(observer => request.Targets.ToArray()
            .Select(target => new PerceptionPair(observer.Entity, target.Entity, 1d, 1d, PerceptionPairKind.Visible, 1d)))]);

    /// <summary>Uses the target at a live position, returning where the player stood (in the active frame's profile coordinates when outside).</summary>
    internal WorldPoint Use(Vector3 target, EntityId entity)
    {
        AimActivationAt(Session, WorldPoint.From(target));
        return UseFromHere(entity);
    }

    /// <summary>Uses a portal from a metre in front of its door, on the side it is used from, facing it.</summary>
    internal WorldPoint Use(DaggerfallSitePortal portal, EntityId entity)
    {
        Vector3 normal = Assert.NotNull(portal.Normal);
        Session.State.PlayerControl.MoveTo(portal.Position.ToVector() + normal);
        Session.State.PlayerControl.YawRadians = WorldRpg.Kit.Actors.ActorHeading.Yaw(-normal);
        Session.State.PlayerControl.PitchRadians = 0F;
        return UseFromHere(entity);
    }

    /// <summary>Stands the player in reach of a live position, facing it.</summary>
    internal void AimAt(Vector3 target) => AimActivationAt(Session, WorldPoint.From(target));

    internal WorldPoint UseFromHere(EntityId entity)
    {
        WorldPoint stood = Session.Sites.ActiveProfile.Kind == DaggerfallWorldProfileKind.Exterior
            ? Session.Exterior.ExteriorSitePosition(Session.State.PlayerControl.Position!.Value)
            : Session.State.PlayerControl.Position!.Value;
        See(entity);
        Submit(new { action = "loot" });
        return stood;
    }

    /// <summary>What the prompt says aiming at a live position shows only <paramref name="entity"/>; nothing is used.</summary>
    internal DaggerfallActivationAim? Prompt(Vector3 target, EntityId entity)
    {
        AimActivationAt(Session, WorldPoint.From(target));
        See(entity);
        Hold();
        return Session.Activation.Aimed;
    }

    /// <summary>Sight from here on is the real Engine's: its perception over the scene, which a run otherwise scripts.</summary>
    internal void SeeThrough(IPerceptionService real) => _perception.Responder = real.QueryVisibility;

    private void See(EntityId entity) =>
        _perception.Responder = request => Receipt([.. request.Targets.Span.ToArray().Select(candidate => new PerceptionPair(1, candidate.Entity, 1d, 1d,
            candidate.Entity == entity.Value ? PerceptionPairKind.Visible : PerceptionPairKind.Occluded, 1d))]);

    /// <summary>One admitted update carrying a UI action.</summary>
    internal void Submit(object action) => Session.Update(new ProductUpdate(OuterUpdate(++_step), [Ui(JsonSerializer.Serialize(action))]));

    public void Dispose() => Session.Dispose();

    /// <summary>Admits a profile's content, terrain textures included, to a scripted content service.</summary>
    internal static void Admit(ContentFake content, DaggerfallSiteProfile profile) => PopulateContent(content, profile);
}
