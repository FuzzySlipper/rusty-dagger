using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Testing;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using Xunit.Abstractions;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Den #12450: Verifies against real Engine interior collision that every party-hire recruit placed in
/// real rooms (including both halls of the Knights of the Dragon in Daggerfall, Fighters Guilds, Mages
/// Guilds, and taverns) stands on a real floor, clear of walls, furniture, and other actors.
/// </summary>
[Collection(RealEnginePerformance.Name)]
public sealed class PartyHirePlacementEngineTests(ITestOutputHelper output)
{
    private static readonly SharedFixture<AssembledWorld> Shared = new(() => new AssembledWorld());

    [Fact]
    public void Hires_in_knights_of_the_dragon_and_daggerfall_halls_stand_on_floor_clear_of_walls_and_actors()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallSiteRecord daggerfall = world.Definitions.Locations.Records.Single(record =>
            record.Region == 17 && string.Equals(record.Name, "Daggerfall", StringComparison.OrdinalIgnoreCase)
            && record.Kind == DaggerfallSiteKind.TownCity);

        // Collect every real interior in Daggerfall city that offers a party hire:
        // Knightly Orders (including both Knights of the Dragon halls), Fighters Guilds, Mages Guilds, and Taverns.
        var hireBuildings = daggerfall.Exterior!.Buildings.Values
            .Where(b => b.Source.BuildingType == 15
                || (b.Source.BuildingType == 11
                    && (b.Source.FactionId is 40 or 41
                        || (world.Definitions.Factions.Factions.TryGetValue(b.Source.FactionId, out DaggerfallFactionDefinition? faction)
                            && (faction.GuildGroup == 9 || faction.Type == 10 || StringComparer.Ordinal.Equals(faction.TypeName, "KnightlyGuard"))))))
            .OrderBy(b => b.Source.BuildingType)
            .ThenBy(b => b.Source.FactionId)
            .ThenBy(b => b.Id.BlockY)
            .ThenBy(b => b.Id.BlockX)
            .ThenBy(b => b.Id.Index)
            .ToArray();

        int knightsOfDragonCount = hireBuildings.Count(b => b.Source.BuildingType == 11
            && world.Definitions.Factions.Factions.TryGetValue(b.Source.FactionId, out DaggerfallFactionDefinition? f)
            && f.Name.Contains("Dragon", StringComparison.OrdinalIgnoreCase));
        Assert.True(knightsOfDragonCount >= 2, $"Expected at least 2 Knights of the Dragon halls in Daggerfall, found {knightsOfDragonCount}.");

        // Check ALL guildhalls/knightly halls in Daggerfall (including both Knights of the Dragon halls) plus every
        // distinct tavern source layout in Daggerfall so every hire-offering interior geometry is covered.
        var selected = hireBuildings.Where(b => b.Source.BuildingType == 11)
            .Concat(hireBuildings.Where(b => b.Source.BuildingType == 15)
                .DistinctBy(b => (b.Source.Id.SourceKey, b.Source.Id.Index)))
            .ToList();

        List<DaggerfallSiteProfile> rooms = [];
        foreach (var building in selected)
        {
            DaggerfallWorldProfileKey key = DaggerfallWorldProfileIds.Interior(daggerfall.Id, building.Id);
            if (world.Profiles.TryGet(key, out DaggerfallSiteProfile profile))
                rooms.Add(profile);
        }
        Assert.NotEmpty(rooms);

        Dictionary<string, ReadOnlyMemory<byte>> files = BuildRoomEngineContent(world, rooms);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });

        int checkedRooms = 0;
        int checkedHires = 0;
        List<string> failures = [];

        foreach (DaggerfallSiteProfile room in rooms)
        {
            host.Call(real =>
            {
                using DaggerfallSession session = StartRoomSession(world, real, room, files);
                // Also verify multiple hires in the same room (hall's own recruit + a deal sellsword) stay clear of
                // walls, furniture, static NPCs, and each other.
                if (room.InteriorBuilding is { } ib && room.Site is { } s)
                {
                    session.Roster.BindSellswords((_, _) => ["hire-mercenary"]);
                    session.Roster.MaterializeStaticNpcs(room);
                }

                ActorState[] hires = [.. session.State.Actors.All
                    .Where(actor => actor.DurableId != DaggerfallActorIdentity.PlayerEntityId
                        && actor.Actor.TryGet<ActorOriginComponent>(out ActorOriginComponent? origin)
                        && origin.Origin.SlotKey is string slot
                        && slot.StartsWith("party-hire/", StringComparison.Ordinal))];

                Assert.True(hires.Length >= 2, $"Expected hall recruit + deal sellsword in {room.ProfileKey.LogicalId}, got {hires.Length}.");
                checkedRooms++;

                SpatialMovementSystem spatial = session.Spatial;
                CharacterShapeConfig shape = spatial.CurrentController.Shape;
                CharacterStepEnvironment env = default;

                foreach (ActorState hire in hires)
                {
                    checkedHires++;
                    Vector3 feet = hire.Position.ToVector();

                    // 1. Floor check directly under the hire's feet.
                    SpatialHit floor = spatial.CastRay(feet + Vector3.UnitY * 0.6f, -Vector3.UnitY, 2.0f,
                        ReadOnlyMemory<SpatialEntityCollider>.Empty, env);
                    if (!floor.Present || floor.StartSolid || floor.Normal.Y <= 0.5f || MathF.Abs(floor.Point.Y - feet.Y) > 0.15f)
                    {
                        failures.Add($"{room.ProfileKey.LogicalId} ({room.InteriorBuilding?.Building.SourceKey}): hire {hire.DurableId} at {hire.Position} is not on floor (present={floor.Present}, startSolid={floor.StartSolid}, floorY={floor.Point.Y:F2}, normalY={floor.Normal.Y:F2}).");
                        continue;
                    }

                    // 2. Full standing controller capsule overlap against world geometry AND all other actors (including other hires).
                    SpatialEntityCollider[] others = [.. session.State.Actors.All
                        .Where(other => other.DurableId != hire.DurableId
                            && other.DurableId != DaggerfallActorIdentity.PlayerEntityId
                            && !other.IsDefeated)
                        .Select(other =>
                        {
                            Vector3 c = other.Position.ToVector() + Vector3.UnitY * DaggerfallActorPlacement.SummonSeparation;
                            return new SpatialEntityCollider(other.Actor.Entity.Value, c - new Vector3(0.45f), c + new Vector3(0.45f), 0, 0, true, false, false);
                        })];
                    Vector3 capsuleCenter = feet + Vector3.UnitY * (shape.StandingHeight * 0.5f + shape.ContactSkin + shape.ClearancePadding);
                    SpatialHit body = spatial.OverlapCapsule(capsuleCenter, shape.StandingHeight * 0.5f - shape.Radius,
                        shape.Radius + shape.ClearancePadding, others, env);
                    if (body.Present)
                    {
                        failures.Add($"{room.ProfileKey.LogicalId} ({room.InteriorBuilding?.Building.SourceKey}): hire {hire.DurableId} at {hire.Position} overlaps wall/furniture/actor (entity={body.Entity}, point={body.Point}).");
                    }
                }
            });
        }

        output.WriteLine($"Checked {checkedHires} hires across {checkedRooms} real Daggerfall rooms (including {knightsOfDragonCount} Knights of the Dragon halls).");
        Assert.True(checkedHires >= selected.Count * 2, $"Expected at least {selected.Count * 2} hires checked, got {checkedHires}.");
        Assert.Empty(failures);
    }

    [Fact]
    public void Entering_both_knights_of_the_dragon_halls_from_daggerfall_exterior_places_hires_clear_of_walls()
    {
        AssembledWorld world = Shared.Value;
        DaggerfallSiteRecord daggerfall = world.Definitions.Locations.Records.Single(record =>
            record.Region == 17 && string.Equals(record.Name, "Daggerfall", StringComparison.OrdinalIgnoreCase)
            && record.Kind == DaggerfallSiteKind.TownCity);
        DaggerfallSiteProfile exterior = world.Profiles.Require(DaggerfallWorldProfileIds.Exterior(daggerfall.Id));
        DaggerfallSiteProfile[] dragonHalls = [.. daggerfall.Exterior!.Buildings.Values
            .Where(b => b.Source.BuildingType == 11
                && world.Definitions.Factions.Factions.TryGetValue(b.Source.FactionId, out DaggerfallFactionDefinition? f)
                && f.Name.Contains("Dragon", StringComparison.OrdinalIgnoreCase))
            .OrderBy(b => b.Id.BlockY).ThenBy(b => b.Id.BlockX).ThenBy(b => b.Id.Index)
            .Select(b => world.Profiles.Require(DaggerfallWorldProfileIds.Interior(daggerfall.Id, b.Id)))];
        Assert.True(dragonHalls.Length >= 2);

        Dictionary<string, ReadOnlyMemory<byte>> files = BuildRoomEngineContent(world, [.. world.NearbyExteriors(daggerfall.Id), .. dragonHalls]);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        host.Call(real =>
        {
            using DaggerfallSession session = StartRoomSession(world, real, exterior, files);
            foreach (DaggerfallSiteProfile hall in dragonHalls)
            {
                // Reproduce world.enter: recall on the exterior (sets _groundAwaited) then enter the building.
                DaggerfallSiteAnchor doorstep = exterior.RequireAnchor(DaggerfallLocationAssembly.StartAnchor);
                Assert.True(session.Sites.TryRelocatePlayer(exterior.ProfileKey, doorstep));
                DaggerfallSiteAnchor insideStart = hall.Anchors.TryGetValue(DaggerfallLocationAssembly.StartAnchor, out DaggerfallSiteAnchor? s)
                    ? s
                    : new("start", hall.Project.PlayerPosition ?? default, 0f, 0f);
                Assert.True(session.Sites.TryEnterBuilding(hall.ProfileKey, insideStart));
                Assert.False(session.Exterior.CollisionPending);

                ActorState hire = Assert.Single(session.State.Actors.All, actor =>
                    actor.DurableId != DaggerfallActorIdentity.PlayerEntityId
                    && actor.Actor.TryGet<ActorOriginComponent>(out ActorOriginComponent? origin)
                    && origin.Origin.SlotKey is string slot
                    && slot.StartsWith("party-hire/", StringComparison.Ordinal));

                SpatialMovementSystem spatial = session.Spatial;
                CharacterShapeConfig shape = spatial.CurrentController.Shape;
                Vector3 feet = hire.Position.ToVector();
                SpatialHit floor = spatial.CastRay(feet + Vector3.UnitY * 0.6f, -Vector3.UnitY, 2.0f,
                    ReadOnlyMemory<SpatialEntityCollider>.Empty, default);
                Assert.True(floor.Present && !floor.StartSolid && floor.Normal.Y > 0.5f && MathF.Abs(floor.Point.Y - feet.Y) <= 0.15f,
                    $"{hall.ProfileKey.LogicalId}: hire at {hire.Position} not on floor.");
                Vector3 capsuleCenter = feet + Vector3.UnitY * (shape.StandingHeight * 0.5f + shape.ContactSkin + shape.ClearancePadding);
                SpatialHit body = spatial.OverlapCapsule(capsuleCenter, shape.StandingHeight * 0.5f - shape.Radius,
                    shape.Radius + shape.ClearancePadding, ReadOnlyMemory<SpatialEntityCollider>.Empty, default);
                Assert.False(body.Present, $"{hall.ProfileKey.LogicalId}: hire at {hire.Position} overlaps wall/furniture at {body.Point}.");
                output.WriteLine($"{hall.ProfileKey.LogicalId}: knight placed clear at {hire.Position}");
                Assert.True(session.TryTransitionTo(exterior.ProfileKey));
            }
        });
    }

    private static DaggerfallSession StartRoomSession(AssembledWorld world, IEngineContext real, DaggerfallSiteProfile room,
        IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files)
    {
        var perception = PerceptionFake.Create();
        var graphics = new EngineGraphicsOutsideUpdate(real.Graphics);
        EngineContextFake engine = EngineContextFake.Create(real.Content, real.Spatial, graphics, perception.Service,
            random: LodgingRandom.Create(), worldOrigin: real.WorldOrigin, crowd: real.Crowd);
        engine.UseAuthoredContent(real.AuthoredContent);
        ProductContent sky = new(
            new[] { new ProductContentFile(System.Text.Encoding.UTF8.GetBytes(DaggerfallSkyMedia.ManifestPath), files[DaggerfallSkyMedia.ManifestPath]) },
            EngineBundleContent.Create(real.Content, DaggerfallData.DataContainerName, DaggerfallSkyMedia.LogicalRoot, files));
        DaggerfallSessionComposition composition = new(world.Definitions, room, DaggerfallTuning.Defaults, world.Identity)
        {
            Profiles = world.Profiles,
            Sky = DaggerfallSkyMedia.Read(TestSessions.Data(sky)),
            Blocks = world.Blocks,
        };
        return DaggerfallSession.StartNew(engine.Context, composition);
    }

    private static Dictionary<string, ReadOnlyMemory<byte>> BuildRoomEngineContent(AssembledWorld world, IReadOnlyList<DaggerfallSiteProfile> rooms)
    {
        string root = Path.Combine(TestData.RepositoryRoot, "content");
        ContentFake content = new([]);
        foreach (DaggerfallSiteProfile room in rooms)
        {
            PopulateContent(content, room);
            foreach (NormalizedTerrainTexture texture in room.TerrainTextures.Values)
                content.Add(texture.TexturePath, texture.TextureSha256);
            foreach (DaggerfallRdbDoorDefinition door in room.Doors)
                if (door.Visual is { } visual) content.Add(visual.Path, visual.Sha256);
            foreach (DaggerfallCityGateDefinition gate in room.CityGates)
            {
                content.Add(gate.Open.Visual.Path, gate.Open.Visual.Sha256);
                content.Add(gate.Closed.Visual.Path, gate.Closed.Visual.Sha256);
            }
        }
        foreach (DaggerfallMissileVisual visual in world.Source.ClassicPresentation.WorldVisuals)
        {
            content.Add(visual.Path, visual.Sha256);
            foreach (DaggerfallMissileTextureBinding texture in visual.Textures) content.Add(texture.TexturePath, texture.TextureSha256);
        }
        Dictionary<string, ReadOnlyMemory<byte>> files = new(StringComparer.Ordinal);
        foreach (string path in content.Paths.Order(StringComparer.Ordinal))
            files[path] = content.Body(path) ?? TestContentFiles.ReadCopy(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)));
        files[DaggerfallSkyMedia.ManifestPath] = TestContentFiles.ReadCopy(Path.Combine(root, DaggerfallSkyMedia.ManifestPath));
        foreach (string file in TestContentFiles.AllFiles(Path.Combine(root, DaggerfallSkyMedia.LogicalRoot)))
            files[Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/')] = TestContentFiles.ReadCopy(file);
        return files;
    }
}
