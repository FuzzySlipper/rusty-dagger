using System.Buffers.Binary;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Host;
using WorldRpg.Kit;
using WorldRpg.Tests.Shared;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using WorldRpg.Rulesets.Daggerfall.Modules.Loot;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>Session-building helpers shared by the ruleset session suites: content, inputs, updates and receipts.</summary>
internal static class TestSessions
{
    /// <summary>A fast attack as this session's player makes it: the held weapon's tuned timing, at the pace Speed and skill give.</summary>
    internal static DaggerfallAttackTiming FastAttack(DaggerfallSession session)
    {
        IDaggerfallPlayerAttacks attacks = session.PlayerAttack;
        DaggerfallAttackTiming fast = DaggerfallTuning.Defaults.Attacks.For(attacks.WeaponSkill).Fast;
        double scale = attacks.TimeScale(DaggerfallAttackIds.Fast[0]);
        return new(fast.Windup * scale, fast.Commit * scale, fast.Recovery * scale);
    }

    internal static readonly ContentSha256 Hash = new(1, 2, 3, 4);

    internal static DaggerfallSavePayload CapturedSave(string root)
    {
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults));
        return DaggerfallSavePayload.Read(session.CaptureSave());
    }

    /// <summary>A session that has not swung, so its weapon is ready.</summary>
    internal static DaggerfallSession FreshSession(DaggerfallEffectCatalog? effects = null, DaggerfallTuning? tuning = null)
    {
        tuning ??= DaggerfallTuning.Defaults;
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        PerceptionFake perception = PerceptionFake.Create();
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), perception.Service);
        return effects is null
            ? DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, tuning))
            : DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, tuning) { Effects = effects });
    }

    internal static LookReceipt ForwardLook() => new(default, default, Quaternion.Identity, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY);

    /// <summary>Places the fixture player inside the Engine interaction cone for the named world target.</summary>
    internal static void AimActivationAt(DaggerfallSession session, long actorId)
    {
        WorldPoint target = session.State.Actors.Get(actorId).Position;
        session.State.PlayerControl.MoveTo(target.ToVector() + Vector3.UnitZ);
        session.State.PlayerControl.YawRadians = 0f;
        session.State.PlayerControl.PitchRadians = 0f;
    }

    internal static void AimActivationAt(DaggerfallSession session, WorldPoint target)
    {
        session.State.PlayerControl.MoveTo(target.ToVector() + Vector3.UnitZ);
        session.State.PlayerControl.YawRadians = 0f;
        session.State.PlayerControl.PitchRadians = 0f;
    }

    internal static ProductInputEvent Ui(string payload) => Input(InputEventKind.DirectDigital) with
    {
        ValueKind = InputValueKind.ProductPayload,
        PayloadContract = "dagger.ui.action.v1"u8.ToArray(),
        PayloadData = Encoding.UTF8.GetBytes(payload),
    };

    internal static PerceptionReadoutResult Receipt(params PerceptionPair[] pairs) => new(pairs, ReadOnlyMemory<PerceptionAggregate>.Empty, checked((uint)pairs.Length), false, 0, 1, 1, checked((uint)pairs.Length), checked((ulong)pairs.Length), 0, 0, 0, 0);

    internal static readonly DaggerfallSiteId PrivateersHold = new(17, 179);
    internal static readonly DaggerfallSiteId Charing = new(17, 4);

    /// <summary>
    /// The first of a town's taverns, in block order, whose visitors at a minute and in settled weather count a street walker
    /// and someone else besides. Which tavern that is follows where the town's walkers stand, which its imported ground decides.
    /// </summary>
    internal static DaggerfallSiteBuildingSource TavernWithWalkers(DaggerfallDefinitions definitions, DaggerfallSiteRecord town,
        DaggerfallSiteProfile exterior, int minuteOfDay, DaggerfallWeatherKind weather)
    {
        DaggerfallSiteBuildingSource[] buildings = [.. town.Exterior!.Buildings.Values];
        DaggerfallTownShelterAssignment plan = DaggerfallScheduleShelterResolver.ResolveTown(DaggerfallTuning.Defaults.Social.WorldSocialSeed,
            definitions, town, buildings, exterior.Population, minuteOfDay, weather, DaggerfallWeatherShelterElapsed.Settled);
        return buildings.Where(building => building.Source.BuildingType == 15)
            .OrderBy(building => building.Id.BlockY).ThenBy(building => building.Id.BlockX).ThenBy(building => building.Id.Index)
            .First(building => plan.VisitorsFor(building.Id) is { Count: > 1 } visitors && visitors.Any(visitor => visitor.IsExteriorWalker));
    }
    internal static readonly DaggerfallSiteId CastleNecromoghan = new(17, 9);
    internal static readonly DaggerfallSiteId HawkstonCemetery = new(17, 0);
    internal static readonly DaggerfallSiteId TombsOfKlerd = new(0, 11);
    internal static readonly DaggerfallSiteId SmallShip = new(31, 1);
    internal static readonly DaggerfallSiteId LargeShip = new(31, 2);

    /// <summary>Privateer's Hold assembled from its blocks, where a new game starts and most session fixtures stand.</summary>
    internal static DaggerfallSiteProfile ReadInputs(string root) => Assembled(DaggerfallWorldProfileIds.Dungeon(PrivateersHold));

    /// <summary>
    /// The durable identity of the fixed actor Privateer's Hold places by source object <paramref name="index"/> of its
    /// one block: 1 a skeletal warrior, 2 a thief, 3 a giant bat, 4 an orc, 5 an archer, then bats, rats and imps at
    /// 6, 35 and 39-49, 71 and 72, and a skeletal warrior, thieves, a bat and a rat at 103-107.
    /// </summary>
    internal static long HoldActor(int index) =>
        DaggerfallSiteContent.FixedActorIdentity("17/179/dungeon", $"actor/s0000999-rdb/0/0/{index}");

    /// <summary>
    /// The places the session suites stand in, each assembled from its blocks: Privateer's Hold, Castle Necromoghan, the
    /// Hawkston Cemetery and the Tombs of Klerd with their exteriors, both ships, and Charing's exterior with seven of its
    /// buildings (a house, the general store, the Mages Guild, the temple of Kynareth, the bank, a bookseller and a knightly order).
    /// </summary>
    internal static IReadOnlyList<DaggerfallSiteProfile> SuiteSites() =>
    [
        Assembled(DaggerfallWorldProfileIds.Dungeon(PrivateersHold)), Assembled(DaggerfallWorldProfileIds.Dungeon(CastleNecromoghan)),
        Assembled(DaggerfallWorldProfileIds.Dungeon(HawkstonCemetery)), Assembled(DaggerfallWorldProfileIds.Exterior(HawkstonCemetery)),
        Assembled(DaggerfallWorldProfileIds.Dungeon(TombsOfKlerd)), Assembled(DaggerfallWorldProfileIds.Exterior(TombsOfKlerd)),
        Assembled(DaggerfallWorldProfileIds.Exterior(SmallShip)), Assembled(DaggerfallWorldProfileIds.Exterior(LargeShip)),
        Assembled(DaggerfallWorldProfileIds.Exterior(Charing)),
        .. new DaggerfallSiteBuildingId[] { new(1, 1, 0), new(2, 1, 0), new(3, 4, 0), new(3, 1, 13), new(1, 5, 17), new(4, 2, 0), new(3, 2, 14) }
            .Select(building => Assembled(DaggerfallWorldProfileIds.Interior(Charing, building))),
    ];

    /// <summary>The profile a location profile id names, assembled from the shipped data.</summary>
    internal static DaggerfallSiteProfile Assembled(string logicalId) =>
        DaggerfallWorldProfileIds.TryParse(logicalId, out DaggerfallWorldProfileKey key) ? Assembled(key)
            : throw new ArgumentException($"'{logicalId}' is not a location profile id.", nameof(logicalId));

    /// <summary>A location profile assembled from the shipped data as the product assembles it, once per profile for the run.</summary>
    internal static DaggerfallSiteProfile Assembled(DaggerfallWorldProfileKey key) => AssembledProfiles.GetOrAdd(key, value => Assembly.Value.Assemble(value));

    /// <summary>The location assembly over the shipped data and definitions, as the ruleset composes it.</summary>
    internal static readonly Lazy<DaggerfallLocationAssembly> Assembly = new(() =>
    {
        DaggerfallData data = Data(FullContent(TestData.RepositoryRoot));
        DaggerfallWorldMedia media = DaggerfallWorldMedia.Read(data);
        Lazy<DaggerfallProductMedia> product = new(() => DaggerfallSiteContent.ReadProductMedia(data, media, TestPayload.Definitions));
        Lazy<IReadOnlyDictionary<string, DaggerfallWorldMesh>> meshes = new(() => DaggerfallLocationAssembly.ReadMeshIndex(data, media));
        return new DaggerfallLocationAssembly(TestPayload.Definitions, new DaggerfallWorldBlocks(data, WorldVariants(FullContent(TestData.RepositoryRoot))),
            () => product.Value, () => meshes.Value);
    });

    /// <summary>The shipped quests pack's world variants, read against the shipped locations as the ruleset reads them.</summary>
    internal static DaggerfallWorldVariantContent WorldVariants(ProductContent content, DaggerfallDefinitions? definitions = null)
    {
        const string payload = "worldrpg/packs/daggerfall.quests/payload.json";
        Assert.True(content.TryReadFile(payload, out ProductContentFile file), $"The content carries no '{payload}'.");
        return DaggerfallWorldVariantContent.Read([DaggerfallWorldVariantContent.Files(content, "daggerfall.quests", payload, file.Bytes)],
            (definitions ?? TestPayload.Definitions).Locations.Records);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<DaggerfallWorldProfileKey, DaggerfallSiteProfile> AssembledProfiles = new();

    /// <summary>A fixture's own geometry: one collision and navigation artifact and one mesh, drawn with no materials.</summary>
    internal static DaggerfallSiteGeometry FixtureGeometry(string spatialPath, ContentSha256 spatialSha256, ulong navigationGridId, string meshPath, ContentSha256 meshSha256,
        IReadOnlyList<DaggerfallMeshMaterialBinding>? materials = null) =>
        new(navigationGridId, [new DaggerfallSiteSpatialPart("fixture", spatialPath, spatialSha256)],
            [new DaggerfallSiteMesh(meshPath, meshSha256, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One), materials ?? [])]);

    /// <summary>Every collision and navigation part of a profile, by content path, for a real Engine host to serve.</summary>
    internal static Dictionary<string, ReadOnlyMemory<byte>> SpatialFiles(DaggerfallSiteProfile profile) =>
        profile.Geometry.Spatial.DistinctBy(part => part.Path).ToDictionary(part => part.Path,
            part => (ReadOnlyMemory<byte>)TestContentFiles.ReadCopy(Path.Combine(TestData.RepositoryRoot, "content", part.Path)), StringComparer.Ordinal);

    /// <summary>A spatial session holding every collision and navigation part of a profile, placed in the profile's frame as a session places them.</summary>
    internal static SpatialMovementSystem SpatialOf(IEngineContext engine, DaggerfallSiteProfile profile, SpatialTuning tuning)
    {
        SpatialMovementSystem spatial = new(engine.Spatial, engine.Content, null, tuning);
        try
        {
            _ = spatial.ApplyContentArtifactResidency(profile.Geometry.Spatial.Select((part, index) => new SpatialContentArtifactPlacement(
                checked((ulong)index + 1), part.Path, part.Sha256, ColumnOffset: part.ColumnOffset, RowOffset: part.RowOffset)), [], profile.Geometry.NavigationGridId);
            return spatial;
        }
        catch { spatial.Dispose(); throw; }
    }

    internal static NormalizedActorSprite SpriteFor(DaggerfallSiteProfile inputs, string actorId) => inputs.ActorSprites.First(pair => inputs.Project.Actors[pair.Key].ActorId.Value == actorId).Value;

    /// <summary>
    /// The eager product-wide media every location draws from: every world media artifact other than
    /// the audio clips its bundle serves, and the classic media group's inventory with the artifacts it lists.
    /// </summary>
    internal static IEnumerable<ProductContentFile> ProductMediaFiles(string root)
    {
        string contentRoot = Path.Combine(root, "content");
        foreach (string file in TestContentFiles.AllFiles(Path.Combine(contentRoot, DaggerfallWorldMedia.Root)))
        {
            string relative = Path.GetRelativePath(contentRoot, file).Replace(Path.DirectorySeparatorChar, '/');
            if (!relative.StartsWith(DaggerfallWorldMedia.AudioRoot + "/", StringComparison.Ordinal))
                yield return TestContentFiles.Admitted(file);
        }

        foreach (ProductContentFile file in ClassicGroupFiles(root)) yield return file;
    }

    /// <summary>The classic media group's inventory and the artifacts it lists, which the world media references.</summary>
    internal static IEnumerable<ProductContentFile> ClassicGroupFiles(string root)
    {
        string contentRoot = Path.Combine(root, "content");
        yield return new ProductContentFile(Encoding.UTF8.GetBytes(DaggerfallWorldMedia.ClassicInventoryPath),
            TestContentFiles.Read(Path.Combine(contentRoot, DaggerfallWorldMedia.ClassicInventoryPath)));
        foreach (string path in ClassicGroupArtifacts(root))
            yield return TestContentFiles.Admitted(Path.Combine(contentRoot, path));
    }

    internal static ProductContent FullContent(string root, params string[] selectedPublicationRoots)
    {
        ArgumentNullException.ThrowIfNull(selectedPublicationRoots);
        string[] selectedRoots = selectedPublicationRoots
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Select(root => root.TrimEnd('/'))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        // The selected form omits the publications not named but keeps the product-wide media and the per-block
        // world every location draws from; only the full form installs the score.
        return ContentWithContainers(root, out _,
            selectedRoots.Length == 0 ? selectedRoots : [.. selectedRoots, DaggerfallWorldMedia.Root, DaggerfallWorldBlocks.Root, .. ClassicGroupArtifacts(root)]);
    }

    /// <summary>
    /// The content the product runs with: the tracked <c>content/</c> tree it stages, the data container a real import
    /// packed and the shipped music container, installed beside it as the Host opens them.
    /// </summary>
    internal static ProductContent StagedContent(string root, out BundleContentFake bundles) => ContentWithContainers(root, out bundles);

    /// <summary>The full content with one root left out of the data container, as an import that lacks it would pack it.</summary>
    internal static ProductContent FullContentWithout(string root, string missingRoot) => ContentWithContainers(root, out _, excludedRoot: missingRoot);

    /// <summary>
    /// The full content with one file's bytes rewritten: a data container entry, as an import that published them so would
    /// pack them, or a tracked content file, as an edit to it would leave it.
    /// </summary>
    internal static ProductContent FullContentWithEntry(string root, string path, Func<byte[], byte[]> rewrite) =>
        ContentWithContainers(root, out _, rewritten: (path, rewrite));

    /// <summary>The derived content a test reads through the containers its content installs, as a composition does.</summary>
    /// <summary>The derived content over a test's containers: the data container and, where one is installed, the classic-art container.</summary>
    internal static DaggerfallData Data(ProductContent content) =>
        new(content, TryOpen(content, DaggerfallData.DataContainerName), TryOpen(content, DaggerfallData.ClassicArtContainerName));

    /// <summary>The derived content a content fake holds the bodies of, as product content a session reads by path.</summary>
    internal static DaggerfallData DataOf(ContentFake fake) => new(new ProductContent(fake.Paths
        .Where(path => fake.Body(path) is not null)
        .Select(path => new ProductContentFile(Encoding.UTF8.GetBytes(path), fake.Body(path)!)).ToArray()), null);

    /// <summary>Resolves a bundle over the content and the containers it installs, as the Host does.</summary>
    internal static GameCompositionResolution Resolve(ProductContent content, GameBundleId bundle) =>
        GameCompositionResolver.Resolve(content, bundle, Installed(content));

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ProductContent, IReadOnlyList<InstalledContent>> InstalledByContent = [];

    /// <summary>The containers a test's content installs, each opened once for that content as the Host opens them once.</summary>
    internal static IReadOnlyList<InstalledContent> Installed(ProductContent content) => InstalledByContent.GetValue(content, static value =>
    {
        List<InstalledContent> installed = [];
        foreach (string name in new[] { DaggerfallData.DataContainerName, DaggerfallMusicBundle.ContainerName, DaggerfallData.ClassicArtContainerName, DaggerfallAnimations.ContainerName })
            if (TryOpen(value, name) is { } container) installed.Add(new InstalledContent(name, container));
        return installed;
    });

    /// <summary>A container the content installs, or null when it installs none of that name (or has no Engine service to open one).</summary>
    private static ProductContentBundle? TryOpen(ProductContent content, string name)
    {
        try { return content.OpenContainer(name); }
        catch (Exception exception) when (exception is EngineCallException or FileNotFoundException or NotSupportedException or InvalidOperationException) { return null; }
    }

    private static ProductContent ContentWithContainers(string root, out BundleContentFake bundles, IReadOnlyCollection<string>? selectedPublicationRoots = null,
        string? excludedRoot = null, (string Path, Func<byte[], byte[]> Rewrite)? rewritten = null)
    {
        string contentRoot = Path.Combine(root, "content");
        bundles = new();
        List<ProductContentFile> eager = [];
        // The tracked tree is the product's own content, staged whole.
        foreach (string file in Directory.GetFiles(Path.Combine(contentRoot, "worldrpg"), "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(contentRoot, file).Replace(Path.DirectorySeparatorChar, '/');
            if (rewritten is { } tracked && tracked.Path == relative)
            {
                byte[] bytes = tracked.Rewrite(TestContentFiles.ReadCopy(file));
                eager.Add(new ProductContentFile(Encoding.UTF8.GetBytes(relative), bytes));
                bundles.AddEager(relative, bytes);
                continue;
            }
            eager.Add(TestContentFiles.Admitted(file));
            bundles.AddEagerFile(relative, file);
        }

        // The data container a real import packed, installed beside the product; each body is read when the
        // product first uses it.
        bundles.Container(TestDataContainers.Data);
        foreach ((string path, ContentReferenceInfo entry) in TestDataContainers.Entries(TestDataContainers.Data))
        {
            if (selectedPublicationRoots is { Count: > 0 }
                && !selectedPublicationRoots.Any(selected => path.StartsWith(selected + "/", StringComparison.Ordinal) || string.Equals(path, selected, StringComparison.Ordinal))
                && !IsGlobalContentMetadata(path) && path != InstalledContent.DescriptionPath)
                continue;
            if (excludedRoot is not null && path.StartsWith(excludedRoot + "/", StringComparison.Ordinal)) continue;
            if (rewritten is { } edit && edit.Path == path)
            {
                bundles.Add(TestDataContainers.Data, path, edit.Rewrite(TestContentFiles.ReadCopy(Path.Combine(contentRoot, path))));
                continue;
            }
            string file = Path.Combine(contentRoot, path);
            bundles.AddEntry(TestDataContainers.Data, path, entry.Sha256, entry.ByteLength, () => TestContentFiles.Body(file));
        }

        if (selectedPublicationRoots is not { Count: > 0 } && TestDataContainers.Exists(TestDataContainers.Music))
        {
            bundles.Container(TestDataContainers.Music);
            foreach ((string path, ContentReferenceInfo entry) in TestDataContainers.Entries(TestDataContainers.Music))
                bundles.AddEntry(TestDataContainers.Music, path, entry.Sha256, entry.ByteLength, () => TestDataContainers.Read(TestDataContainers.Music, path));
        }

        // The developer's classic-art container, which a full import with --classic-art packs beside the data.
        if (selectedPublicationRoots is not { Count: > 0 } && TestDataContainers.Exists(TestDataContainers.ClassicArt))
        {
            bundles.Container(TestDataContainers.ClassicArt);
            foreach ((string path, ContentReferenceInfo entry) in TestDataContainers.Entries(TestDataContainers.ClassicArt))
                bundles.AddEntry(TestDataContainers.ClassicArt, path, entry.Sha256, entry.ByteLength, () => TestDataContainers.Read(TestDataContainers.ClassicArt, path));
        }

        // The animations container as the art pack names its clips. The session tests' animation service never reads a pack's
        // bytes, so a checkout without the container still has one; PublishedContentDeliveryTests holds the real one to the pack.
        if (selectedPublicationRoots is not { Count: > 0 })
        {
            bundles.Container(DaggerfallAnimations.ContainerName);
            using JsonDocument payload = JsonDocument.Parse(TestContentFiles.Read(Path.Combine(contentRoot, "worldrpg/packs/daggerfall.art-replacements/payload.json")));
            foreach (JsonProperty clip in payload.RootElement.GetProperty("artReplacements").GetProperty("splatPeople").GetProperty("clips").EnumerateObject())
            {
                string path = clip.Value.GetProperty("path").GetString()!;
                bundles.AddEntry(DaggerfallAnimations.ContainerName, path, DaggerfallContentHash.Parse(clip.Value.GetProperty("sha256").GetString()!, "the art pack"),
                    (ulong)clip.Value.GetProperty("byteLength").GetInt64(), () => TestDataContainers.Read(TestDataContainers.Animations, path));
            }
        }

        return new ProductContent(eager.ToArray(), bundles);
    }

    private static bool IsGlobalContentMetadata(string relative) =>
        relative.StartsWith("worldrpg/payloads/", StringComparison.Ordinal)
        || relative.StartsWith("worldrpg/bundles/", StringComparison.Ordinal)
        || relative.StartsWith("worldrpg/tuning/", StringComparison.Ordinal)
        || relative.StartsWith("worldrpg/media/", StringComparison.Ordinal)
            && string.Equals(Path.GetExtension(relative), ".json", StringComparison.OrdinalIgnoreCase);

    /// <summary>The content paths of the classic media group's artifacts, which the world media references.</summary>
    private static IReadOnlyList<string> ClassicGroupArtifacts(string root)
    {
        using JsonDocument document = JsonDocument.Parse(TestContentFiles.Read(Path.Combine(root, "content", DaggerfallWorldMedia.ClassicInventoryPath)));
        return [.. document.RootElement.GetProperty("artifacts").EnumerateArray().Select(artifact => artifact.GetProperty("path").GetString()!)];
    }

    /// <summary>The bytes of one top-level property's value, or null when the document has no such property.</summary>
    internal static ReadOnlyMemory<byte>? TopLevelSection(byte[] document, string name) =>
        // The explicit nullable matters: a bare null here converts through byte[] to an empty memory.
        TopLevelSectionRange(document, name) is (int start, int length) ? document.AsMemory(start, length) : (ReadOnlyMemory<byte>?)null;

    /// <summary>
    /// The document with one top-level property's value replaced by <paramref name="json"/>, every other
    /// byte as it was. The reader steps over the other values without building them.
    /// </summary>
    internal static byte[] ReplaceTopLevelSection(byte[] document, string name, string json)
    {
        (int start, int length) = TopLevelSectionRange(document, name)
            ?? throw new ArgumentException($"The document has no top-level '{name}' property.", nameof(name));
        byte[] value = Encoding.UTF8.GetBytes(json);
        byte[] result = new byte[document.Length - length + value.Length];
        document.AsSpan(0, start).CopyTo(result);
        value.CopyTo(result.AsSpan(start));
        document.AsSpan(start + length).CopyTo(result.AsSpan(start + value.Length));
        return result;
    }

    private static (int Start, int Length)? TopLevelSectionRange(byte[] document, string name)
    {
        Utf8JsonReader reader = new(document);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            bool match = reader.ValueTextEquals(name);
            if (!reader.Read()) return null;
            int start = checked((int)reader.TokenStartIndex);
            reader.Skip();
            if (match) return (start, checked((int)reader.BytesConsumed) - start);
        }
        return null;
    }

    internal static ProductContent ContentAt(string root, string relativeDirectory)
    {
        string contentRoot = Path.Combine(root, "content");
        string selected = Path.Combine(contentRoot, relativeDirectory);
        return new ProductContent(TestContentFiles.AllFiles(selected)
            .Select(TestContentFiles.Admitted)
            .ToArray());
    }

    /// <summary>
    /// The given sites and every exterior an exterior among them streams around it, for a fake content service to
    /// serve: a session standing in a town opens its neighbours' blocks too.
    /// </summary>
    internal static void PopulateStreamedContent(ContentFake content, IEnumerable<DaggerfallSiteProfile> sites)
    {
        DaggerfallSiteProfile[] given = [.. sites];
        IEnumerable<DaggerfallSiteProfile> neighbours = given
            .Where(site => site.ProfileKind == DaggerfallWorldProfileKind.Exterior && site.Site is not null)
            .SelectMany(site => NearbyExteriorKeys(site.Site!.Value).Where(key => Assembly.Value.Places(key)).Select(Assembled));
        foreach (DaggerfallSiteProfile profile in given.Concat(neighbours).DistinctBy(profile => profile.ProfileKey)) PopulateContent(content, profile);
    }

    /// <summary>The exterior of every location an exterior window centred on <paramref name="site"/> streams, a step across its map pixel's edge included.</summary>
    internal static IEnumerable<DaggerfallWorldProfileKey> NearbyExteriorKeys(DaggerfallSiteId site)
    {
        DaggerfallSiteRecord centre = TestPayload.Definitions.Locations.Records.Single(record => record.Id == site);
        return TestPayload.Definitions.Locations.Records
            .Where(record => record.Exterior is not null
                && Math.Abs(record.Exterior.MapPixelX - centre.MapPixelX) <= 4 && Math.Abs(record.Exterior.MapPixelY - centre.MapPixelY) <= 4)
            .Select(record => DaggerfallWorldProfileIds.Exterior(record.Id));
    }

    internal static void PopulateContent(ContentFake content, DaggerfallSiteProfile inputs)
    {
        foreach ((string path, ContentSha256 sha256) in PresentedArtifacts(inputs)) content.Add(path, sha256);
        // A house whose door opens has its mesh read, for the part of its texture the door's face shows.
        foreach (string path in inputs.Doors.Where(door => door.Face is not null).Select(door => inputs.Geometry.Meshes[door.Face!.Mesh].Path).Distinct(StringComparer.Ordinal))
            content.Add(path, TestContentFiles.Read(Path.Combine(TestData.RepositoryRoot, "content", path)));
        // The session resolves the DOM's art by media identity through the published group inventory,
        // so this fake serves the real group: its generated inventory and every artifact it describes.
        foreach ((string path, byte[] bytes) in PublishedUiArt(TestData.RepositoryRoot)) content.Add(path, bytes);
    }

    /// <summary>
    /// The published files a session at this profile resolves by path and digest, read from the checkout, for a
    /// real Engine host to admit beside the UI art.
    /// </summary>
    internal static IEnumerable<KeyValuePair<string, ReadOnlyMemory<byte>>> PresentedFiles(string root, DaggerfallSiteProfile inputs) =>
        PresentedArtifacts(inputs).Select(artifact => artifact.Path).Distinct(StringComparer.Ordinal)
            .Select(path => KeyValuePair.Create(path, (ReadOnlyMemory<byte>)TestContentFiles.Read(Path.Combine(root, "content", path))));

    /// <summary>
    /// Every artifact a session at this profile resolves by path and digest: its collision and meshes, and
    /// everything its appearance opens - materials with their season, glass and frame textures, sprites, billboards, eager
    /// audio, the classic presentation, missile visuals, doors, action models, city gates, decorations, the ground pile and
    /// the exterior terrain.
    /// </summary>
    internal static IEnumerable<(string Path, ContentSha256 Sha256)> PresentedArtifacts(DaggerfallSiteProfile inputs)
    {
        foreach (DaggerfallSiteSpatialPart part in inputs.Geometry.Spatial) yield return (part.Path, part.Sha256);
        foreach (DaggerfallSiteMesh mesh in inputs.Geometry.Meshes) yield return (mesh.Path, mesh.Sha256);
        foreach (NormalizedMaterial material in inputs.Materials)
        {
            yield return (material.TexturePath, material.TextureSha256);
            if (material.WinterTexture is { } winter) yield return (winter.Path, winter.Sha256);
            if (material.RainTexture is { } rain) yield return (rain.Path, rain.Sha256);
            foreach (ContentArtifact? glass in new[] { material.SummerGlass, material.WinterGlass, material.RainGlass })
                if (glass is not null) yield return (glass.Path, glass.Sha256);
            foreach (ContentArtifact frame in material.Frames?.Textures ?? []) yield return (frame.Path, frame.Sha256);
        }
        foreach (NormalizedActorSprite sprite in inputs.ActorSprites.Values.Concat(inputs.MobileSprites.Values))
        {
            foreach (NormalizedActorSprite variant in sprite.Female is { } female ? [sprite, female] : new[] { sprite })
            {
                yield return (variant.TexturePath, variant.TextureSha256);
                if (variant.Corpse is { } corpse) yield return (corpse.TexturePath, corpse.TextureSha256);
                if (variant.Glow is { } glow) yield return (glow.Path, glow.Sha256);
            }
        }
        foreach (NormalizedBillboardSprite sprite in inputs.BillboardSprites.Values) yield return (sprite.TexturePath, sprite.TextureSha256);
        foreach (NormalizedAudioClip clip in inputs.Audio) yield return (clip.Path, clip.Sha256);
        foreach (NormalizedClassicEffect effect in inputs.ClassicPresentation.Effects) yield return (effect.TexturePath, effect.TextureSha256);
        foreach (NormalizedClassicWeapon weapon in inputs.ClassicPresentation.Weapons.Values) yield return (weapon.TexturePath, weapon.TextureSha256);
        foreach (DaggerfallMissileVisual visual in inputs.ClassicPresentation.WorldVisuals)
        {
            yield return (visual.Path, visual.Sha256);
            foreach (DaggerfallMissileTextureBinding texture in visual.Textures) yield return (texture.TexturePath, texture.TextureSha256);
        }
        foreach (DaggerfallRdbDoorDefinition door in inputs.Doors)
            if (door.Visual is { } visual) yield return (visual.Path, visual.Sha256);
        foreach (DaggerfallDungeonActionModelDefinition model in inputs.DungeonActionModels) yield return (model.Visual.Path, model.Visual.Sha256);
        foreach (DaggerfallCityGateDefinition gate in inputs.CityGates)
        {
            yield return (gate.Open.Visual.Path, gate.Open.Visual.Sha256);
            yield return (gate.Closed.Visual.Path, gate.Closed.Visual.Sha256);
        }
        foreach (DaggerfallSiteDecoration decoration in inputs.Decorations)
        {
            yield return (decoration.Summer.TexturePath, decoration.Summer.TextureSha256);
            yield return (decoration.Winter.TexturePath, decoration.Winter.TextureSha256);
        }
        foreach (NormalizedBillboardSprite ground in inputs.GroundContainerSprites ?? []) yield return (ground.TexturePath, ground.TextureSha256);
        foreach (NormalizedTerrainTexture texture in inputs.TerrainTextures.Values) yield return (texture.TexturePath, texture.TextureSha256);
    }

    /// <summary>The published UI art group as admitted content: the inventory and the artifacts it names.</summary>
    /// <remarks>
    /// The paper doll's worn-item images are thousands of files, so the repository's group is read once per
    /// test run and shared; a session reads only the ones it draws.
    /// </remarks>
    internal static IEnumerable<(string Path, byte[] Bytes)> PublishedUiArt(string root) =>
        root == TestData.RepositoryRoot ? RepositoryUiArt.Value : ReadPublishedUiArt(root);

    private static readonly Lazy<(string Path, byte[] Bytes)[]> RepositoryUiArt = new(() => [.. ReadPublishedUiArt(TestData.RepositoryRoot)]);

    private static IEnumerable<(string Path, byte[] Bytes)> ReadPublishedUiArt(string root)
    {
        foreach (string identity in new[] { DaggerfallUiArt.InventoryPath, DaggerfallUiArt.CharacterInventoryPath, DaggerfallUiArt.PaperDollInventoryPath })
        {
            string inventoryPath = Path.Combine(root, "content", identity);
            byte[] inventory = TestContentFiles.ReadCopy(inventoryPath);
            yield return (identity, inventory);
            using JsonDocument document = JsonDocument.Parse(inventory);
            foreach (JsonElement artifact in document.RootElement.GetProperty("artifacts").EnumerateArray())
            {
                string path = artifact.GetProperty("path").GetString()!;
                yield return (path, TestContentFiles.ReadCopy(Path.Combine(root, "content", path)));
            }
        }
        // A site appearance admits the refreshed world effects and their particle glow, the items dropped piles stand
        // as, and the refreshed surfaces its walls, floors and ceilings draw, with its own textures and a window's own glass,
        // and the banners of arms its town hangs its notice boards' sheets and its street dressing.
        DaggerfallArtReplacements art = DaggerfallArtReplacements.Read(TestContentFiles.Read(Path.Combine(root, "content", "worldrpg/packs/daggerfall.art-replacements/payload.json")), "daggerfall.art-replacements");
        IEnumerable<string> world = art.All.SelectMany(replacement => new[] { replacement.World?.File.Path, replacement.DyeMask?.World?.File.Path }).OfType<string>();
        foreach (string path in art.Effects.Values.Select(effect => effect.Path).Append(art.EffectGlow!.Path).Concat(art.Meshes.Values.Select(mesh => mesh.File.Path)).Concat(world)
                     .Concat(art.Surfaces.Values.SelectMany(surface => new[] { surface.File.Path, surface.Glass?.Path }).OfType<string>())
                     .Concat(art.Heraldry.Values.Select(arms => arms.Banner.Path))
                     .Concat(art.NoticeBoard is { } board ? [board.Bounty.Path, board.Decree.Path, board.Notice.Path] : [])
                     .Concat(art.TownDressing.Select(piece => piece.Sprite.File.Path)).Distinct())
            yield return (path, TestContentFiles.ReadCopy(Path.Combine(root, "content", path)));

        string baseShadersDir = Path.Combine(root, "content", "worldrpg", "packs", "daggerfall.base", "shaders");
        if (Directory.Exists(baseShadersDir))
        {
            foreach (string shaderFile in Directory.GetFiles(baseShadersDir, "*.wgsl").Order(StringComparer.Ordinal))
            {
                string rel = Path.GetRelativePath(Path.Combine(root, "content"), shaderFile).Replace('\\', '/');
                yield return (rel, TestContentFiles.ReadCopy(shaderFile));
            }
        }
    }

    internal static ContentSha256 Digest(ReadOnlySpan<byte> bytes)
    {
        byte[] hash = SHA256.HashData(bytes);
        return new ContentSha256(
            BinaryPrimitives.ReadUInt64BigEndian(hash.AsSpan(0, 8)),
            BinaryPrimitives.ReadUInt64BigEndian(hash.AsSpan(8, 8)),
            BinaryPrimitives.ReadUInt64BigEndian(hash.AsSpan(16, 8)),
            BinaryPrimitives.ReadUInt64BigEndian(hash.AsSpan(24, 8)));
    }

    internal static ContentFake MediaContent(List<string> releases)
    {
        ContentFake content = new(releases);
        content.Add("mesh/hold.json", Hash);
        content.Add("sprite/enemy.png", Hash);
        content.Add("audio/swing.wav", Hash);
        content.Add("audio/hit.wav", Hash);
        content.Add("audio/hit2.wav", Hash);
        content.Add("audio/hit3.wav", Hash);
        content.Add("audio/hit4.wav", Hash);
        content.Add("audio/hit5.wav", Hash);
        content.Add("effect/blood0.png", Hash);
        content.Add("effect/blood1.png", Hash);
        content.Add("effect/blood2.png", Hash);
        content.Add("effect/sparkle.png", Hash);
        content.Add("effect/fire-missile.png", Hash);
        content.Add("effect/fire-impact.png", Hash);
        content.Add("sprite/treasure.png", Hash);
        return content;
    }

    internal static DaggerfallSiteProfile MediaInputs(int primaryChance = 50, IReadOnlyList<int>? primaryFrames = null, bool includeAlternate = true, bool directional = false, IReadOnlyList<NormalizedAudioClip>? audio = null, string? preferredRestState = null, NormalizedClassicPresentation? classic = null, IReadOnlyList<NormalizedAtlasFrame>? actorFrames = null, IReadOnlyList<int>? rangedFrames = null, bool shortAttackDirection = false, IReadOnlyList<NormalizedBillboardSprite>? groundContainerSprites = null, DaggerfallActorFeedback? feedback = null, long spriteActorId = 11, NormalizedActorSprite? corpse = null, IReadOnlyList<DaggerfallSiteDecoration>? decorations = null)
    {
        NormalizedSpriteState idle = new("idle", [0], 10F, true)
        {
            Orientations = directional
                ? Enumerable.Range(0, 8).ToDictionary(sector => sector, sector => (IReadOnlyList<uint>)(sector == 6 ? [1] : [0]))
                : new Dictionary<int, IReadOnlyList<uint>>(),
        };
        NormalizedSpriteState move = new("move", [0], 10F, true);
        NormalizedSpriteState hurt = new("hurt", [1], 10F, false);
        NormalizedSpriteState attack = new("primaryAttack", [2, 3], 10F, false)
        {
            Orientations = directional
                ? Enumerable.Range(0, 8).ToDictionary(sector => sector, sector => (IReadOnlyList<uint>)(sector == 6 && shortAttackDirection ? [3] : sector == 6 ? [3, 2] : [2, 3]))
                : new Dictionary<int, IReadOnlyList<uint>>(),
        };
        Dictionary<string, NormalizedSpriteState> states = new()
        {
            [idle.Name] = idle,
            [move.Name] = move,
            [hurt.Name] = hurt,
            [attack.Name] = attack,
        };
        if (preferredRestState is not null && !states.ContainsKey(preferredRestState)) states.Add(preferredRestState, new(preferredRestState, [0], 10F, true));
        if (rangedFrames is not null) states.Add("rangedAttack1", new("rangedAttack1", [0, 1, 2, 3], 10F, false));
        NormalizedActorSprite sprite = new("sprite/enemy.png", Hash, 32, 32,
            actorFrames ?? [new NormalizedAtlasFrame(0, 0, 0, 8, 8), new NormalizedAtlasFrame(1, 8, 0, 8, 8), new NormalizedAtlasFrame(2, 16, 0, 8, 8), new NormalizedAtlasFrame(3, 24, 0, 8, 8)],
            0, new Vector2(.5F, 0F), Vector2.One)
        {
            Feedback = feedback,
            Corpse = corpse,
            States = states,
            PreferredRestState = preferredRestState,
            AttackSequences = includeAlternate
                ? [new NormalizedAttackSequence(100 - primaryChance, primaryFrames ?? [0]), new NormalizedAttackSequence(primaryChance, [1])]
                : [new NormalizedAttackSequence(100, primaryFrames ?? [0])],
            RangedAttackSequence = rangedFrames is null ? null : new NormalizedAttackSequence(100, rangedFrames, "rangedAttack1"),
        };
        return new DaggerfallSiteProfile(
            new ProjectFacts(null, new Dictionary<long, AuthoredActor>()),
            FixtureGeometry("spatial/hold.json", Hash, 1, "mesh/hold.json", Hash),
            new AuthoredWorldAppearance(new Color(1, 1, 1, 1), new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One), true, RenderLayer.Scene),
            new PlayerInitialLook(0, 0),
            [],
            new Dictionary<long, NormalizedActorSprite> { [spriteActorId] = sprite },
            null,
            audio ??
            [
                new NormalizedAudioClip("swing", "audio/swing.wav", Hash),
                new NormalizedAudioClip("hit1", "audio/hit.wav", Hash),
                new NormalizedAudioClip("hit2", "audio/hit2.wav", Hash),
                new NormalizedAudioClip("hit3", "audio/hit3.wav", Hash),
                new NormalizedAudioClip("hit4", "audio/hit4.wav", Hash),
                new NormalizedAudioClip("hit5", "audio/hit5.wav", Hash),
            ],
            classic,
            groundContainerSprites: groundContainerSprites) { Decorations = decorations ?? [] };
    }

    /// <param name="fireSpell">Also publish the fire missile (looping) and impact, on two frames each, at <c>effect/fire-missile.png</c> and <c>effect/fire-impact.png</c>.</param>
    internal static NormalizedClassicPresentation ClassicEffects(IReadOnlyList<Vector2>? bloodDisplaySizes = null, bool fireSpell = false)
    {
        IReadOnlyList<NormalizedAtlasFrame> frames = [new NormalizedAtlasFrame(0, 0, 0, 8, 8)];
        IReadOnlyList<NormalizedAtlasFrame> spellFrames = [new NormalizedAtlasFrame(0, 0, 0, 8, 8), new NormalizedAtlasFrame(1, 8, 0, 8, 8)];
        Vector2 Size(int sourceRecordOrdinal) => sourceRecordOrdinal < 3 && bloodDisplaySizes is { Count: 3 } ? bloodDisplaySizes[sourceRecordOrdinal] : Vector2.One;
        NormalizedClassicEffect Effect(string name, string mediaId, int sourceRecordOrdinal, string path) => new(name, mediaId, sourceRecordOrdinal, path, Hash, 8, 8, frames, new Vector2(.5F, .5F), Size(sourceRecordOrdinal), [0], 10F, false);
        NormalizedClassicEffect Spell(string name, string mediaId, int sourceRecordOrdinal, string path, bool loops) => new(name, mediaId, sourceRecordOrdinal, path, Hash, 16, 8, spellFrames, new Vector2(.5F, .5F), new Vector2(.4F, .4F), [0, 1], loops ? 5F : 15F, loops);
        return new NormalizedClassicPresentation(new Dictionary<string, NormalizedClassicWeapon>(), [Effect("blood0", "effect.blood.0", 0, "effect/blood0.png"), Effect("blood1", "effect.blood.1", 1, "effect/blood1.png"), Effect("blood2", "effect.blood.2", 2, "effect/blood2.png"), Effect("magicSparkle", "effect.sparkle.magic", 3, "effect/sparkle.png"),
            .. fireSpell ? new[] { Spell("fireMissile", "effect.missile.fire", 0, "effect/fire-missile.png", true), Spell("fireImpact", "effect.impact.fire", 1, "effect/fire-impact.png", false) } : []]);
    }

    internal static NormalizedClassicPresentation ClassicWeapon()
    {
        // As Daggerfall.Import publishes them: each frame a full 320x200 reference canvas with its placement applied.
        IReadOnlyList<NormalizedAtlasFrame> frames = [new NormalizedAtlasFrame(0, 0, 0, 320, 200)];
        string[] names = ["idle", "strikeDown", "strikeDownLeft", "strikeLeft", "strikeRight", "strikeDownRight", "strikeUp"];
        // Each strike plays the one cell five times, as long as a classic melee strike, so it reaches the hit frame.
        IReadOnlyDictionary<string, NormalizedClassicWeaponAction> actions = names.Select((name, sourceRecordOrdinal) => new NormalizedClassicWeaponAction(name, sourceRecordOrdinal, 0, 1, "right", name == "idle" ? .1F : .4F, 10F, name == "idle", 0, 0) { Sequence = name == "idle" ? null : [0, 0, 0, 0, 0] }).ToDictionary(action => action.Name);
        return new NormalizedClassicPresentation(new Dictionary<string, NormalizedClassicWeapon> { ["weapon.dagger.steel"] = new("weapon.dagger.steel", "weapon/dagger.png", Hash, 320, 200, frames, new Vector2(.5F, .5F), Vector2.One, [0], actions) }, [])
        {
            CompatibleItemVisuals = new Dictionary<string, string> { ["iron-dagger"] = "weapon.dagger.steel" },
            Viewmodel = new ClassicViewmodelStyle(0),
        };
    }

    /// <summary>One advance receipt reading the given frame of a playing sprite.</summary>
    internal static SpritePlaybackAdvanceResult Reading(uint frameId, uint frameIndex) =>
        new(default, new SpritePlaybackReadout(frameId, frameIndex, SpritePlaybackState.Playing, 0d, 0, 0, false), true);

    internal static DaggerfallSiteAppearance.ActorVisual Visual(DaggerfallSiteAppearance presentation)
    {
        FieldInfo field = typeof(DaggerfallSiteAppearance).GetField("actors", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return ((Dictionary<long, DaggerfallSiteAppearance.ActorVisual>)field.GetValue(presentation)!)[11];
    }

    internal static ActorsState EmptyActors()
    {
        ActorsState actors = new();
        actors.CreatePlayer(99, new EntityTypeId("player"), new StatsComponent(), "health", DaggerfallActorFactory.PlayerCapabilities);
        return actors;
    }
    internal static WorldRpg.Kit.Inventory.EquipmentRead RightHand(string itemId) => new([new WorldRpg.Kit.Inventory.EquipmentAssignment(new WorldRpg.Kit.Inventory.EquipmentSlotId("right-hand"), new WorldRpg.Kit.Inventory.UniqueInventoryItem(1, new WorldRpg.Kit.Inventory.InventoryItemId(itemId)))], 1, 1);
    internal static ActorsState ActorsAt(WorldPoint point) => ActorsWithNpc(12, HealthyMechanics(), point);

    internal static ActorsState ActorsWithNpc(long durableId, StatsComponent stats, WorldPoint point)
    {
        ActorsState actors = new();
        actors.CreatePlayer(DaggerfallActorIdentity.PlayerEntityId, new EntityTypeId("player"), new StatsComponent(), "health", DaggerfallActorFactory.PlayerCapabilities);
        actors.CreateActor(durableId, new EntityTypeId("test"), stats, new ActorPose(point, 0f), "health", DaggerfallActorFactory.NonPlayerCapabilities);
        return actors;
    }

    /// <summary>Daggerfall's sight over these actors and the site's sprites, with the player's eye and body as the session's.</summary>
    internal static DaggerfallActorSight Sight(IReadOnlyDictionary<long, DaggerfallActorDefinition> authored, Func<DaggerfallSiteProfile> inputs) =>
        new(authored, TestPayload.Definitions, inputs, (float)DaggerfallTuning.Defaults.Camera.EyeHeight, PlayerBodyMiddle);

    /// <summary>Halfway up the Engine's default standing body, as the session's player sight takes it.</summary>
    internal const float PlayerBodyMiddle = .9F;

    internal static StatsComponent HealthyMechanics()
    {
        Stat maximum = new(100);
        StatsComponent stats = new();
        stats.AddStat(StatId.Parse("health-maximum"), maximum);
        stats.AddTrack(TrackId.Parse("health"), new Track(maximum, 100));
        return stats;
    }

    internal static int EffectCount(DaggerfallSiteAppearance presentation) => ((List<DaggerfallSiteAppearance.EffectVisual>)typeof(DaggerfallSiteAppearance).GetField("effects", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(presentation)!).Count;
    internal static DaggerfallSiteAppearance.EffectVisual Effect(DaggerfallSiteAppearance presentation) => Assert.Single((List<DaggerfallSiteAppearance.EffectVisual>)typeof(DaggerfallSiteAppearance).GetField("effects", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(presentation)!);
    internal static DaggerfallSiteAppearance.ViewmodelVisual Viewmodel(DaggerfallSiteAppearance presentation) => Assert.IsType<DaggerfallSiteAppearance.ViewmodelVisual>(typeof(DaggerfallSiteAppearance).GetField("viewmodel", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(presentation));

    internal static (DaggerfallSession Session, AppearanceFake Appearance, PerceptionFake Perception) VisibleEnemySession(List<string> releases, double distance = 1d, Action<EngineContextFake>? engineCreated = null) =>
        VisibleEnemySession(releases, out _, distance, engineCreated);

    /// <summary>The same visible-enemy session, also handing back the spatial fake that answers its contact queries.</summary>
    internal static (DaggerfallSession Session, AppearanceFake Appearance, PerceptionFake Perception) VisibleEnemySession(List<string> releases, out SpatialFake spatial, double distance = 1d, Action<EngineContextFake>? engineCreated = null, IRandomService? random = null)
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        spatial = SpatialFake.Create(releases);
        PerceptionFake perception = PerceptionFake.Create();
        perception.Receipt = Receipt(new PerceptionPair((ulong)HoldActor(1), 1, distance, 1d, PerceptionPairKind.Visible, distance));
        AppearanceFake appearance = new(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, appearance, perception.Service, random: random);
        engineCreated?.Invoke(engine);
        DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults));
        session.FacesPlayer(HoldActor(1));
        return (session, appearance, perception);
    }

    /// <summary>Turns an actor to the player, as one that begins a blow stands, whatever distance the scripted sight reports.</summary>
    internal static void FacesPlayer(this DaggerfallSession session, long id)
    {
        ActorState actor = session.State.Actors.Get(id);
        actor.ApplyPose(new(actor.Position, ActorHeading.Yaw(session.State.PlayerControl.Position!.Value.ToVector() - actor.Position.ToVector())));
    }

    /// <summary>The spatial fake a session was composed over, which answers its contact queries.</summary>
    internal static SpatialFake Spatial(this DaggerfallSession session) =>
        (SpatialFake)(object)((IEngineContext)typeof(DaggerfallSession).GetField("_engine", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(session)!).Spatial;

    /// <summary>
    /// Crouches (or stands) the player as the crouch toggle leaves them, so the next use is a crouched one; the scripted
    /// spatial service keeps the stance it is handed.
    /// </summary>
    internal static void Crouch(this DaggerfallSession session, bool crouched = true) =>
        session.State.PlayerControl.Motion = session.State.PlayerControl.Motion with { Stance = crouched ? CharacterStance.Crouched : CharacterStance.Standing };

    /// <summary>The swing and touch volumes of a session meet the given actors' bodies.</summary>
    internal static void Touches(this DaggerfallSession session, params long[] actors)
    {
        ulong[] entities = [.. actors.Select(actor => (actor == DaggerfallActorIdentity.PlayerEntityId ? session.State.Actors.Player.Actor : session.State.Actors.Get(actor).Actor).Entity.Value)];
        // Contact at the query's own origin, so a fixture's other geometry occludes nothing.
        session.Spatial().OverlapContactsResult = request => Touching(request.Start.Translation, entities);
        // A swing's level rays meet the first of them too; a ray straight up or down is a floor probe, which the
        // fixture's own floor keeps answering, and one that isn't given their bodies, as for a wall in the way, meets none.
        Func<SpatialRaycastRequest, SpatialHit> floor = session.Spatial().FloorHit;
        session.Spatial().FloorHit = request => MathF.Abs(request.Direction.Y) > .9f ? floor(request)
            : !MemoryMarshal.ToEnumerable(request.Entities).Any(body => entities.Contains(body.Entity)) ? default
            : new SpatialHit(true, SpatialHitKind.Entity, entities[0], 0, 0, 0, 0, 0, default,
                request.Origin + request.Direction * .5f, -request.Direction, .5d, 0d, 0d, false, true);
    }

    /// <summary>Records that the player's sweep met <paramref name="actor"/>, for a fact that fires a timed swing's impact by hand.</summary>
    internal static void SweptInto(this DaggerfallSession session, long actor) =>
        ((DaggerfallCombatRules)typeof(DaggerfallSession).GetField("_combat", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(session)!).SetSweptTarget(actor);

    /// <summary>Whether an enemy strike at <paramref name="target"/> has yet to reach its damage frame.</summary>
    internal static bool StrikeInFlightAt(this DaggerfallSession session, long target) =>
        ((DaggerfallActorActivities)typeof(DaggerfallSession).GetField("_activities", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(session)!).HoldsStrikeAt(target);

    /// <summary>
    /// Runs ordinary updates of <paramref name="admitted"/> steps from <paramref name="step"/> until no enemy strike at
    /// <paramref name="target"/> waits for its damage frame any more, as a swing or shot reaches it on the activity clock;
    /// returns the next update's step.
    /// </summary>
    internal static ulong RunToDamageFrame(DaggerfallSession session, ulong step, long target = DaggerfallActorIdentity.PlayerEntityId, uint admitted = 1)
    {
        for (int update = 0; update < 600; update++)
        {
            session.Update(new ProductUpdate(OuterUpdate(step) with { AdmittedStepCount = admitted }, []));
            step += admitted;
            if (!session.StrikeInFlightAt(target)) return step;
        }
        throw new InvalidOperationException($"No strike at {target} reached its damage frame.");
    }

    /// <summary>Resolves an explicit strike whose swing volume touches its target, as standing in reach of it would.</summary>
    internal static void Strike(this DaggerfallSession session, ExplicitMeleeRequest request)
    {
        SpatialFake spatial = session.Spatial();
        Func<SpatialContactQueryRequest, SpatialContactResult> answer = spatial.OverlapContactsResult;
        Func<SpatialRaycastRequest, SpatialHit> rays = spatial.FloorHit;
        if (session.State.Actors.TryGet(request.TargetId, out _)) session.Touches(request.TargetId);
        try { session.ResolveExplicitMelee(request); }
        finally { (spatial.OverlapContactsResult, spatial.FloorHit) = (answer, rays); }
    }

    /// <summary>
    /// The admitted step a swing decided at <paramref name="decided"/> lands on, as its rhythm's release ends (a person's
    /// unless it says otherwise), at the sixty steps a second of <see cref="OuterUpdate"/>.
    /// </summary>
    internal static ulong WindUpEnd(ulong decided, DaggerfallStrikeRhythm rhythm = DaggerfallStrikeRhythm.Person) =>
        decided + (ulong)Math.Ceiling(DaggerfallTuning.Defaults.Activity.Strikes.For(rhythm).ImpactSeconds * 60d - 1e-9);

    /// <summary>Runs ordinary updates from <paramref name="from"/> through a swing's release, where its blow lands (a person's unless it says otherwise).</summary>
    internal static void RunWindUp(DaggerfallSession session, ulong from, ulong decided, DaggerfallStrikeRhythm rhythm = DaggerfallStrikeRhythm.Person)
    {
        for (ulong step = from; step <= WindUpEnd(decided, rhythm); step++) session.Update(new ProductUpdate(OuterUpdate(step), []));
    }

    /// <summary>A contact result touching the given entities, in order.</summary>
    internal static SpatialContactResult Touching(params ulong[] entities) => Touching(Vector3.Zero, entities);

    /// <summary>A contact result touching the given entities at one point.</summary>
    internal static SpatialContactResult Touching(Vector3 point, ulong[] entities) => new(
        entities.Select(entity => new SpatialContact(SpatialHitKind.Entity, entity, 0, 0, 0, 0, point, Vector3.Zero, 0d, .1d, false)).ToArray(),
        false, false, 1, 1);

    internal static long PlayerHealth(DaggerfallSession session) => session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).ValueInt64;

    /// <summary>Let a fixture's ordinary equipment change finish before testing a subsequent attack.</summary>
    internal static void FinishEquipmentDelay(DaggerfallSession session)
    {
        var delay = DaggerfallSavePayload.Read(session.CaptureSave()).EquipCountdown;
        double seconds = Math.Max(delay.RightSeconds, delay.LeftSeconds);
        while (seconds > 0)
        {
            double step = Math.Min(1, Math.Max(0.001, seconds + 1e-6));
            session.Update(new ProductUpdateState((float)step));
            seconds -= step;
        }
    }

    internal static ProductUpdateFacts OuterUpdate(ulong simulationStep) => new(ProductLifecycleState.Running, 1, 1, simulationStep, simulationStep, 60, 1, 0, 1d / 60d);

    /// <summary>
    /// Runs the product's loading screen to its end. The update that accepts a new game, a load or a game
    /// change only shows the screen; each later update runs one phase, and the update after the last clears
    /// the screen and reaches the session as usual. Every update carries <paramref name="facts"/>.
    /// </summary>
    internal static void FinishLoading(WorldRpgProduct product, ProductUpdateFacts facts)
    {
        Assert.NotNull(product.Loading);
        for (int update = 0; update < 8 && product.Loading is not null; update++) product.Update(new ProductUpdate(facts, []));
        Assert.Null(product.Loading);
    }

    internal static void FinishLoading(WorldRpgProduct product, ulong step) => FinishLoading(product, OuterUpdate(step));

    /// <summary>Runs a death's fade to black (the tuning's 2 seconds, at 60 steps a second), after which its choices open.</summary>
    internal static void FinishDeathFade(WorldRpgProduct product, ulong step)
    {
        for (int update = 0; update < 121; update++) product.Update(new ProductUpdate(OuterUpdate(step), []));
        Assert.Equal(1d, RunningSession(product).DeathView.Fade);
    }

    /// <summary>The Daggerfall session the Host runs now: the title's, a new game's or a loaded one's.</summary>
    internal static DaggerfallSession RunningSession(WorldRpgProduct product) => Assert.IsType<DaggerfallSession>(product.Session);

    /// <summary>A playback receipt that completes, as a sprite's one-shot does at its last frame.</summary>
    internal static SpritePlaybackAdvanceResult CompletedMarker(uint frame) => new(
        Array.Empty<SpritePlaybackMarkerCrossing>(),
        new SpritePlaybackReadout(frame, 1, SpritePlaybackState.Completed, 0D, 0, frame, true),
        true);

    internal static ProductInputEvent Input(InputEventKind kind, InputEdge edge = InputEdge.None, KeyboardControl keyboard = KeyboardControl.None, float x = 0F, float y = 0F, InputPhase phase = InputPhase.None, string intent = "") => new(kind, edge, InputDevice.None, InputChannel.None, InputAxis.None, keyboard, PointerButton.None, ControllerButton.None, ControllerAxis.None, InputClearReason.None, InputValueKind.None, phase, InputProvenance.None, default, default, default, x, y, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, Encoding.UTF8.GetBytes(intent), ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty);

    /// <summary>The key or mouse button an action starts on (<c>attack</c>, <c>map</c>) going down.</summary>
    internal static ProductInputEvent Down(string action) => KeyOf(action, InputEdge.Pressed);

    /// <summary>The key or mouse button an action starts on coming up.</summary>
    internal static ProductInputEvent Up(string action) => KeyOf(action, InputEdge.Released);

    /// <summary>A press and release of an action's key inside one update.</summary>
    internal static ProductInputEvent[] Tap(string action) => [Down(action), Up(action)];

    private static ProductInputEvent KeyOf(string action, InputEdge edge)
    {
        ActionControl key = DaggerfallInput.All.Single(declared => declared.Name == action).Key;
        return key.PointerButton == PointerButton.None ? Input(InputEventKind.Key, edge, keyboard: key.Keyboard)
            : Input(InputEventKind.PointerButton, edge) with { PointerButton = key.PointerButton };
    }

    /// <summary>The player's input with every key where it starts, or where <paramref name="options"/> says the player put it.</summary>
    internal static PlayerInputSystem PlayerInput(PlayerOptionsFake? options = null)
    {
        DaggerfallTuning tuning = DaggerfallTuning.Defaults;
        return new(DaggerfallInput.Create((options ?? new PlayerOptionsFake()).Alone(), tuning.PlayerControl, tuning.ControllerInput), DaggerfallInput.Movement);
    }

    /// <summary>The attack button going down.</summary>
    internal static ProductInputEvent AttackDown => Down("attack");

    /// <summary>The attack button coming up.</summary>
    internal static ProductInputEvent AttackUp => Up("attack");

    /// <summary>A click of the attack button inside one update, which the attack clock reads as a tap.</summary>
    internal static ProductInputEvent[] AttackTap => [AttackDown, AttackUp];

    /// <summary>Runs an update for every admitted step of <paramref name="seconds"/> at <see cref="OuterUpdate"/>'s rate, from <paramref name="step"/>, leaving it at the next step.</summary>
    internal static void RunSeconds(DaggerfallSession session, ref ulong step, double seconds)
    {
        for (int remaining = (int)Math.Ceiling(seconds * 60d - 1e-9); remaining > 0; remaining--) session.Update(new ProductUpdate(OuterUpdate(step++), []));
    }

    /// <summary>One physical controller button edge, as the shell publishes it.</summary>
    internal static ProductInputEvent PadButton(ControllerButton button, InputEdge edge) =>
        Input(InputEventKind.ControllerButton, edge, x: edge == InputEdge.Pressed ? 1F : 0F) with
        {
            Device = InputDevice.Controller,
            Channel = InputChannel.Button,
            ValueKind = InputValueKind.Digital,
            ControllerButton = button,
            Phase = edge == InputEdge.Pressed ? InputPhase.Pressed : InputPhase.Released,
            Provenance = InputProvenance.Physical,
        };

    /// <summary>The default tuning payload with one test mutation applied.</summary>
    internal static byte[] MutatedTuning(string repositoryRoot, Action<JsonObject> mutate)
    {
        JsonObject tuning = JsonNode.Parse(TestContentFiles.ReadText(Path.Combine(repositoryRoot, "content/worldrpg/tuning/daggerfall.defaults/payload.json")))!.AsObject();
        mutate(tuning);
        return Encoding.UTF8.GetBytes(tuning.ToJsonString());
    }

    internal static DaggerfallSiteProfile SameContentAt(DaggerfallSiteProfile source, DaggerfallSiteId site, DaggerfallWorldProfileKind kind, string logicalId, ProjectFacts? facts = null) => new(
        facts ?? (kind == DaggerfallWorldProfileKind.Exterior
            ? new ProjectFacts(new WorldPoint(1f, 1f, 1f), source.Project.Actors)
            : source.Project),
        source.Geometry,
        source.WorldAppearance,
        source.InitialLook,
        source.Materials,
        source.ActorSprites,
        source.MobileSprites,
        source.Audio,
        source.ClassicPresentation,
        site,
        kind == DaggerfallWorldProfileKind.Dungeon ? source.Doors : [],
        kind,
        logicalId,
        source.Portals,
        source.Anchors.Values.ToArray(),
        source.Lights,
        source.GroundContainerSprites,
        kind == DaggerfallWorldProfileKind.Dungeon ? source.DungeonMap : null,
        kind == DaggerfallWorldProfileKind.Dungeon ? source.DungeonActions : [],
        kind == DaggerfallWorldProfileKind.Dungeon ? source.DungeonActionModels : []);

    /// <summary>A town's exterior walked by <paramref name="population"/> in place of its own source population, with no portals.</summary>
    internal static DaggerfallSiteProfile TownWithPopulation(DaggerfallSiteProfile town, IReadOnlyList<DaggerfallPopulationPlacement> population) => new(
        new ProjectFacts(town.Project.PlayerPosition, new Dictionary<long, AuthoredActor>()),
        town.Geometry,
        town.WorldAppearance,
        town.InitialLook,
        town.Materials,
        town.ActorSprites,
        town.MobileSprites,
        town.Audio,
        town.ClassicPresentation,
        town.Site,
        town.Doors,
        town.ProfileKind,
        town.ProfileKey.LogicalId,
        Array.Empty<DaggerfallSitePortal>(),
        town.Anchors.Values.ToArray(),
        town.Lights,
        town.GroundContainerSprites,
        town.DungeonMap,
        town.DungeonActions,
        town.DungeonActionModels,
        town.InteriorBuilding,
        town.QuestMarkers,
        billboardSprites: town.BillboardSprites,
        terrainTextures: town.TerrainTextures,
        population: population);

    internal static DaggerfallSavePayload RoundTrip(DaggerfallSavePayload value) => DaggerfallSavePayload.Read(DaggerfallSavePayload.Encode(value));
}

/// <summary>Small reusable real-session fixture for focused ruleset tests that need a save/reload boundary.</summary>
internal sealed class ConditionSessionFixture : IDisposable
{
    private readonly DaggerfallDefinitions definitions;
    private readonly DaggerfallSiteProfile inputs;
    private readonly ResolvedCompositionIdentity identity;
    private readonly List<string> releases = [];
    internal DaggerfallSession Session { get; }
    internal EngineContextFake Engine { get; }
    internal DaggerfallDefinitions Definitions => definitions;

    internal ConditionSessionFixture(IRandomService? random = null)
    {
        string root = TestData.RepositoryRoot;
        definitions = TestPayload.Definitions;
        inputs = ReadInputs(root);
        identity = Resolve(FullContent(root), new GameBundleId("daggerfall.classic")).RequireComposition().Identity;
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        Engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), random: random);
        Session = DaggerfallSession.StartNew(Engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults));
    }

    internal DaggerfallSession Restore(RulesetSavePayload saved)
    {
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        return DaggerfallSession.Restore(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults, identity), saved);
    }

    public void Dispose() => Session.Dispose();
}
