using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rusty.Engine;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall.Content;

/// <summary>Which half of the world a published block is.</summary>
internal enum DaggerfallWorldBlockKind { RmbExterior, RmbInterior, Rdb }

/// <summary>
/// A published block's identity: its kind, its source record and, for an RMB interior, its building; for an RMB exterior,
/// the baked variant of it a location variant draws (<see cref="DaggerfallWorldVariantContent"/>), or null for the block as
/// the source places it.
/// </summary>
internal readonly record struct DaggerfallWorldBlockKey(DaggerfallWorldBlockKind Kind, string SourceKey, int? BuildingIndex = null, string? Variant = null)
{
    public override string ToString() => BuildingIndex is int building ? $"{Kind} {SourceKey} building {building}"
        : Variant is { } variant ? $"{Kind} {SourceKey} variant '{variant}'" : $"{Kind} {SourceKey}";
}

/// <summary>A block's collision and navigation artifact: its content path in the bundle and its digest.</summary>
internal sealed record DaggerfallWorldBlockSpatial(string ContentPath, ContentSha256 Sha256, string NavigationId);

/// <summary>The source facts an RDB action model keeps besides its action node.</summary>
internal sealed record DaggerfallWorldBlockModelAction(string ActionId, string Description, ushort ModelIndex, byte RawIndex);

/// <summary>One placed model in its block's frame: a product-wide mesh, its pose and what moves it.</summary>
internal sealed record DaggerfallWorldBlockModel(string Id, string ModelId, string? MeshArtifactId, Vector3 Position, Quaternion Rotation)
{
    internal int? BuildingIndex { get; init; }
    internal string? UnresolvedReason { get; init; }
    internal DaggerfallWorldBlockModelAction? Action { get; init; }
    internal string? DoorId { get; init; }
    /// <summary>A static RDB placement's bounds in the block's frame.</summary>
    internal (Vector3 Minimum, Vector3 Maximum)? Bounds { get; init; }
    /// <summary>A static RDB placement's map visibility samples in the block's frame.</summary>
    internal IReadOnlyList<Vector3> SamplePoints { get; init; } = [];
    /// <summary>A moving RDB placement's model-local bounds.</summary>
    internal (Vector3 Minimum, Vector3 Maximum)? LocalBounds { get; init; }
    internal Vector3[] CollisionVertices { get; init; } = [];
    internal Triangle[] CollisionTriangles { get; init; } = [];
}

/// <summary>One door in its block's frame.</summary>
internal sealed record DaggerfallWorldBlockDoor(string Id, string ModelId, Vector3 Position, Quaternion Rotation, DaggerfallDoorKind Kind, int StartingLockValue)
{
    internal DaggerfallDoorActionSource? Action { get; init; }
    internal (Vector3 Minimum, Vector3 Maximum)? CollisionBounds { get; init; }
    internal int? BuildingIndex { get; init; }
    /// <summary>The source texture an exterior door's face carries, before the location's climate.</summary>
    internal (int Archive, int Record)? Texture { get; init; }
}

/// <summary>Where a static transition door leads: out of a building, into a dungeon, or out of one.</summary>
internal enum DaggerfallWorldBlockTransitionKind { BuildingExit, DungeonEntrance, DungeonExit }

/// <summary>One static transition door in its block's frame: the door plane's centre and the normal a player uses it from.</summary>
internal sealed record DaggerfallWorldBlockTransitionDoor(string Id, DaggerfallWorldBlockTransitionKind Kind, Vector3 Position, Vector3 Normal,
    (Vector3 Minimum, Vector3 Maximum) Bounds);

/// <summary>One state of a city gate: its ARCH3D model and mesh, and its model-local bounds and collision.</summary>
internal sealed record DaggerfallWorldBlockGateState(string ModelId, string MeshArtifactId, (Vector3 Minimum, Vector3 Maximum) LocalBounds,
    Vector3[] CollisionVertices, Triangle[] CollisionTriangles);

/// <summary>One RMB city gate placement in its block's frame, with its open and closed states.</summary>
internal sealed record DaggerfallWorldBlockGate(string Id, string ModelId, Vector3 Position, Quaternion Rotation,
    DaggerfallWorldBlockGateState Open, DaggerfallWorldBlockGateState Closed);

/// <summary>One RMB building sub-record as its block states it.</summary>
internal sealed record DaggerfallWorldBlockBuilding(int Index, int BuildingType, int FactionId, int Quality, int NameSeed, bool HasInterior)
{
    internal DaggerfallBuildingEntryFrame? EntryFrame { get; init; }
}

/// <summary>One RDB random-enemy marker in its block's frame.</summary>
internal sealed record DaggerfallWorldBlockRandomEnemy(string Id, Vector3 Position, int EncounterSlot, int SpawnDistance, bool Passive, string? ActionId);

/// <summary>
/// One published block document, read from the world block bundle: its typed placement facts, and the
/// sections a placing location only re-identifies and moves (people, furniture, lights, scenery, actions)
/// kept as the normalized JSON the location assembly interprets.
/// </summary>
internal sealed class DaggerfallWorldBlockDocument
{
    internal required DaggerfallWorldBlockKey Key { get; init; }
    internal required string PublishedKey { get; init; }
    internal DaggerfallWorldBlockSpatial? Spatial { get; init; }
    /// <summary>The bounds of every placed model in the block's frame, the moving ones included.</summary>
    internal (Vector3 Minimum, Vector3 Maximum)? Bounds { get; init; }
    internal required IReadOnlyList<DaggerfallWorldBlockModel> Models { get; init; }
    internal required IReadOnlyList<DaggerfallWorldBlockDoor> Doors { get; init; }
    internal required IReadOnlyList<DaggerfallWorldBlockTransitionDoor> TransitionDoors { get; init; }
    internal required IReadOnlyList<DaggerfallWorldBlockGate> Gates { get; init; }
    internal Vector3? StartMarker { get; init; }
    /// <summary>Every start marker an RMB exterior places, in source order.</summary>
    internal required IReadOnlyList<Vector3> StartMarkers { get; init; }
    internal Vector3? EnterMarker { get; init; }
    internal required IReadOnlyList<DaggerfallWorldBlockBuilding> Buildings { get; init; }
    internal DaggerfallWorldBlockBuilding? InteriorBuilding { get; init; }
    /// <summary>An RMB exterior's clear automap cells: a 64-by-64 bit grid, cell (x, z) at bit <c>x + 64 z</c>.</summary>
    internal byte[]? ClearGround { get; init; }
    internal required IReadOnlyList<DaggerfallWorldBlockRandomEnemy> RandomEnemies { get; init; }
    internal float? WaterLevel { get; init; }
    internal string? AmbientZone { get; init; }

    /// <summary>The block's normalized sections by their published names; each is a JSON array.</summary>
    internal required IReadOnlyDictionary<string, JsonArray> Sections { get; init; }

    internal JsonArray Section(string name) => Sections.TryGetValue(name, out JsonArray? section) ? section : [];
}

/// <summary>
/// The per-block world publication, read lazily from its root in the data container. Nothing is read at
/// composition: the index is read the first time a location needs a block, and each block document only
/// when a location that places it is assembled, so no block body is held once the documents are interpreted. A block
/// variant's document is read the same way from the quests pack that bakes it.
/// </summary>
internal sealed class DaggerfallWorldBlocks
{

    /// <summary>The bundle's root inside the content store.</summary>
    internal const string Root = "worldrpg/imports/world-blocks";

    /// <summary>The block index's bundle-relative path.</summary>
    internal const string IndexPath = "blocks.json";

    private readonly DaggerfallData _content;
    private readonly DaggerfallWorldVariantContent _variants;
    private readonly object _gate = new();
    private IReadOnlyDictionary<DaggerfallWorldBlockKey, IndexEntry>? _index;

    private sealed record IndexEntry(string Key, string Document, string? Spatial);

    /// <param name="variants">The selected packs' world variants, whose baked block documents a key with a variant reads; none when null.</param>
    internal DaggerfallWorldBlocks(DaggerfallData content, DaggerfallWorldVariantContent? variants = null)
    {
        _content = content ?? throw new ArgumentNullException(nameof(content));
        _variants = variants ?? DaggerfallWorldVariantContent.None;
    }

    /// <summary>The selected packs' world variants.</summary>
    internal DaggerfallWorldVariantContent Variants => _variants;

    /// <summary>The content path a bundle-relative path names, as the Engine resolves it while the bundle is open.</summary>
    internal static string ContentPath(string relativePath) => $"{Root}/{relativePath}";

    /// <summary>Whether the index has been read yet; composition must not read it.</summary>
    internal bool IndexRead { get { lock (_gate) return _index is not null; } }

    /// <summary>
    /// Opens the bundle for one Engine admission that resolves block artifacts by their content path. The
    /// caller disposes it once the admission has read them.
    /// </summary>
    internal DaggerfallDataRoot Open()
    {
        try { return _content.Open(Root); }
        catch (Exception exception) when (exception is FileNotFoundException or KeyNotFoundException or EngineCallException or InvalidOperationException)
        {
            throw new InvalidOperationException(
                $"The per-block world publication ('{Root}' in {_content.Source}) cannot be read: {exception.Message}", exception);
        }
    }

    /// <summary>Whether the publication places a block for this key.</summary>
    internal bool Contains(DaggerfallWorldBlockKey key)
    {
        // Once read, the index answers without opening the bundle again: residency asks per profile.
        lock (_gate)
            if (_index is not null) return _index.ContainsKey(key);
        using DaggerfallDataRoot bundle = Open();
        return RequireIndex(bundle).ContainsKey(key);
    }

    /// <summary>
    /// Reads the documents of the given blocks in one bundle opening. A block the publication does not
    /// carry, or a document that does not read, is reported by name; nothing is skipped. A block variant is read from the
    /// pack that bakes it, and one baked over a base block other than the one the publication carries now is warned of.
    /// </summary>
    internal IReadOnlyDictionary<DaggerfallWorldBlockKey, DaggerfallWorldBlockDocument> Read(IEnumerable<DaggerfallWorldBlockKey> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        DaggerfallWorldBlockKey[] requested = [.. keys.Distinct()];
        using DaggerfallDataRoot bundle = Open();
        IReadOnlyDictionary<DaggerfallWorldBlockKey, IndexEntry> index = RequireIndex(bundle);
        DaggerfallContentDiagnostics diagnostics = new();
        Dictionary<DaggerfallWorldBlockKey, DaggerfallWorldBlockDocument> documents = [];
        foreach (DaggerfallWorldBlockKey key in requested)
        {
            if (key.Variant is not null)
            {
                if (ReadVariant(key, bundle, index, diagnostics) is { } variant) documents.Add(key, variant);
                continue;
            }

            if (!index.TryGetValue(key, out IndexEntry? entry))
            {
                diagnostics.Add($"The per-block world publication carries no block for {key}.");
                continue;
            }

            ReadOnlyMemory<byte> bytes;
            try { bytes = bundle.ReadBytes(entry.Document); }
            catch (Exception exception) when (exception is FileNotFoundException or EngineCallException)
            {
                diagnostics.Add($"Block document '{entry.Document}' of {key} cannot be read from '{Root}' in {_content.Source}: {exception.Message}");
                continue;
            }

            if (ReadDocument(key, entry, ContentPath, bytes, diagnostics) is { } document) documents.Add(key, document);
        }

        diagnostics.ThrowIfAny();
        return documents;
    }

    /// <summary>
    /// A block variant's baked document, read from the pack that bakes it with its spatial artifact beside it. Its stamp of
    /// the base block is compared with the base document the publication carries: a variant baked over a block the import
    /// has changed since still reads, as the edit it was, and the warning names it so it is baked again.
    /// </summary>
    private DaggerfallWorldBlockDocument? ReadVariant(DaggerfallWorldBlockKey key, DaggerfallDataRoot bundle,
        IReadOnlyDictionary<DaggerfallWorldBlockKey, IndexEntry> index, DaggerfallContentDiagnostics diagnostics)
    {
        if (key.Kind != DaggerfallWorldBlockKind.RmbExterior || _variants.Block(key.SourceKey, key.Variant!) is not { } baked)
        {
            diagnostics.Add($"No selected quests pack bakes {key}.");
            return null;
        }

        ReadOnlyMemory<byte> bytes;
        try { bytes = _content.ReadBytes(baked.DocumentPath); }
        catch (FileNotFoundException exception)
        {
            diagnostics.Add($"Block document '{baked.DocumentPath}' of {key} cannot be read: {exception.Message}");
            return null;
        }

        string? stamp;
        using (JsonDocument document = JsonDocument.Parse(bytes)) stamp = DaggerfallBaseContent.OptionalText(document.RootElement, "baseDigest", diagnostics);
        DaggerfallWorldBlockKey baseKey = key with { Variant = null };
        if (index.TryGetValue(baseKey, out IndexEntry? baseEntry))
        {
            string current = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bundle.ReadBytes(baseEntry.Document).Span));
            if (stamp != current)
                System.Diagnostics.Trace.TraceWarning($"Block variant '{baked.DocumentPath}' of quests pack '{baked.Pack}' was baked over another '{key.SourceKey}' "
                    + $"than the one {_content.Source} publishes (baked over {stamp ?? "nothing stated"}, published {current}): it draws its edits over the block as "
                    + "it was then. Run daggerfall-source-tool world-variant-bake.");
        }
        else diagnostics.Add($"Block variant '{baked.DocumentPath}' edits {baseKey}, which the per-block world publication does not carry.");

        return ReadDocument(key, null, relativePath => $"{baked.Root}/{relativePath}", bytes, diagnostics);
    }

    private IReadOnlyDictionary<DaggerfallWorldBlockKey, IndexEntry> RequireIndex(DaggerfallDataRoot bundle)
    {
        lock (_gate)
        {
            if (_index is not null) return _index;
            DaggerfallContentDiagnostics diagnostics = new();
            Dictionary<DaggerfallWorldBlockKey, IndexEntry> index = [];
            try
            {
                using JsonDocument document = JsonDocument.Parse(bundle.ReadBytes(IndexPath));
                JsonElement root = DaggerfallBaseContent.Object(document.RootElement, "world block index", diagnostics);
                foreach (JsonElement value in DaggerfallBaseContent.Array(root, "blocks", diagnostics))
                {
                    JsonElement block = DaggerfallBaseContent.Object(value, "world block index entry", diagnostics);
                    string key = DaggerfallBaseContent.Text(block, "key", diagnostics);
                    DaggerfallWorldBlockKind? kind = Kind(DaggerfallBaseContent.Text(block, "kind", diagnostics));
                    string sourceKey = DaggerfallBaseContent.Text(block, "sourceKey", diagnostics);
                    int? building = DaggerfallBaseContent.OptionalInteger(block, "buildingIndex", diagnostics);
                    string documentPath = DaggerfallBaseContent.Text(block, "document", diagnostics);
                    string? spatial = DaggerfallBaseContent.OptionalText(block, "spatial", diagnostics);
                    if (kind is null || (kind == DaggerfallWorldBlockKind.RmbInterior) != building.HasValue)
                    {
                        diagnostics.Add($"World block index entry '{key}' has an unknown kind or a building index its kind does not take.");
                        continue;
                    }

                    if (!index.TryAdd(new(kind.Value, sourceKey, building), new(key, documentPath, spatial)))
                        diagnostics.Add($"World block index repeats block '{key}'.");
                }
            }
            catch (Exception exception) when (exception is JsonException or FileNotFoundException or EngineCallException)
            {
                diagnostics.Add($"The world block index '{IndexPath}' in '{Root}' cannot be read: {exception.Message}");
            }

            diagnostics.ThrowIfAny();
            return _index = index;
        }
    }

    private static DaggerfallWorldBlockKind? Kind(string value) => value switch
    {
        "rmbExterior" => DaggerfallWorldBlockKind.RmbExterior,
        "rmbInterior" => DaggerfallWorldBlockKind.RmbInterior,
        "rdb" => DaggerfallWorldBlockKind.Rdb,
        _ => null,
    };

    /// <summary>The sections a placing location re-identifies and moves without interpreting them here.</summary>
    private static readonly string[] SectionNames =
        ["questMarkers", "population", "staticNpcs", "propertyContainers", "lights", "billboards", "actors", "randomEnemies", "treasures", "actions", "waterVolumes"];

    /// <param name="entry">The block's index entry, which the document must agree with; null for a pack's baked variant, which has none.</param>
    /// <param name="contentPath">The content path of a path the document names relative to its root.</param>
    private static DaggerfallWorldBlockDocument? ReadDocument(DaggerfallWorldBlockKey key, IndexEntry? entry, Func<string, string> contentPath,
        ReadOnlyMemory<byte> bytes, DaggerfallContentDiagnostics diagnostics)
    {
        string owner = $"Block '{entry?.Key ?? key.ToString()}'";
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            JsonElement root = DaggerfallBaseContent.Object(document.RootElement, owner, diagnostics);
            string publishedKey = DaggerfallBaseContent.Text(root, "key", diagnostics);
            if ((entry is not null && publishedKey != entry.Key)
                || Kind(DaggerfallBaseContent.Text(root, "kind", diagnostics)) != key.Kind
                || DaggerfallBaseContent.Text(root, "sourceKey", diagnostics) != key.SourceKey
                || DaggerfallBaseContent.OptionalInteger(root, "buildingIndex", diagnostics) != key.BuildingIndex
                || DaggerfallBaseContent.OptionalText(root, "variant", diagnostics) != key.Variant)
            {
                diagnostics.Add($"{owner} does not state the identity its index entry gives it.");
                return null;
            }

            DaggerfallWorldBlockSpatial? spatial = null;
            if (root.TryGetProperty("spatial", out JsonElement spatialValue) && spatialValue.ValueKind != JsonValueKind.Null)
            {
                string relativePath = DaggerfallBaseContent.Text(spatialValue, "relativePath", diagnostics);
                if (entry is not null && !StringComparer.Ordinal.Equals(relativePath, entry.Spatial))
                    diagnostics.Add($"{owner} names spatial artifact '{relativePath}' where its index entry names '{entry.Spatial}'.");
                spatial = new(contentPath(relativePath),
                    DaggerfallContentHash.Parse(DaggerfallBaseContent.Text(spatialValue, "contentDigest", diagnostics), $"{owner} spatial artifact"),
                    DaggerfallBaseContent.Text(spatialValue, "navigationId", diagnostics));
            }
            else if (entry?.Spatial is not null) diagnostics.Add($"{owner} states no spatial artifact where its index entry names '{entry.Spatial}'.");

            List<DaggerfallWorldBlockModel> models = [];
            foreach (JsonElement value in DaggerfallBaseContent.Array(root, "models", diagnostics))
                models.Add(ReadModel(value, owner, diagnostics));
            List<DaggerfallWorldBlockDoor> doors = [];
            foreach (JsonElement value in DaggerfallBaseContent.Array(root, "doors", diagnostics))
                doors.Add(ReadDoor(value, owner, diagnostics));
            List<DaggerfallWorldBlockTransitionDoor> transitions = [];
            foreach (JsonElement value in DaggerfallBaseContent.Array(root, "transitionDoors", diagnostics))
            {
                string id = DaggerfallBaseContent.Text(value, "id", diagnostics);
                string name = $"{owner} transition door '{id}'";
                DaggerfallWorldBlockTransitionKind? kind = DaggerfallBaseContent.Text(value, "kind", diagnostics) switch
                {
                    "buildingExit" => DaggerfallWorldBlockTransitionKind.BuildingExit,
                    "dungeonEntrance" => DaggerfallWorldBlockTransitionKind.DungeonEntrance,
                    "dungeonExit" => DaggerfallWorldBlockTransitionKind.DungeonExit,
                    _ => null,
                };
                Vector3 normal = Vector(value, "normal", name, diagnostics);
                if (kind is null) diagnostics.Add($"{name} has an unknown kind.");
                else if (MathF.Abs(normal.Length() - 1F) > 1E-3F) diagnostics.Add($"{name} states a normal that is not a unit vector.");
                else transitions.Add(new(id, kind.Value, Vector(value, "position", name, diagnostics), normal,
                    RequiredBounds(value, "bounds", name, diagnostics)));
            }

            List<DaggerfallWorldBlockGate> gates = [];
            foreach (JsonElement value in DaggerfallBaseContent.Array(root, "gates", diagnostics))
            {
                string id = DaggerfallBaseContent.Text(value, "id", diagnostics);
                string name = $"{owner} gate '{id}'";
                gates.Add(new(id, DaggerfallBaseContent.Text(value, "modelId", diagnostics), Vector(value, "position", name, diagnostics),
                    Rotation(value, "rotation", name, diagnostics),
                    ReadGateState(DaggerfallBaseContent.Property(value, "open", diagnostics), $"{name} open", diagnostics),
                    ReadGateState(DaggerfallBaseContent.Property(value, "closed", diagnostics), $"{name} closed", diagnostics)));
            }

            Vector3[] startMarkers = [.. DaggerfallBaseContent.Array(root, "startMarkers", diagnostics)
                .Select(marker => Vector(marker, "position", $"{owner} start marker", diagnostics))];
            List<DaggerfallWorldBlockBuilding> buildings = [.. DaggerfallBaseContent.Array(root, "buildings", diagnostics).Select(value => ReadBuilding(value, diagnostics))];
            DaggerfallWorldBlockBuilding? interior = root.TryGetProperty("interiorBuilding", out JsonElement interiorValue) && interiorValue.ValueKind != JsonValueKind.Null
                ? ReadBuilding(interiorValue, diagnostics)
                : null;
            if ((key.Kind == DaggerfallWorldBlockKind.RmbInterior) != (interior is not null))
                diagnostics.Add($"{owner} must state its interior building exactly when it is an RMB interior.");
            byte[]? clear = null;
            if (DaggerfallBaseContent.OptionalText(root, "clearGround", diagnostics) is { } clearText)
            {
                try { clear = Convert.FromBase64String(clearText); }
                catch (FormatException) { diagnostics.Add($"{owner} clearGround is not base64."); }
                if (clear is not null && clear.Length != 64 * 64 / 8) diagnostics.Add($"{owner} clearGround is not a 64-by-64 bit grid.");
            }

            List<DaggerfallWorldBlockRandomEnemy> enemies = [];
            foreach (JsonElement value in DaggerfallBaseContent.Array(root, "randomEnemies", diagnostics))
            {
                enemies.Add(new(DaggerfallBaseContent.Text(value, "id", diagnostics), Vector(value, "position", owner, diagnostics),
                    DaggerfallBaseContent.Integer(value, "encounterSlot", diagnostics), DaggerfallBaseContent.Integer(value, "spawnDistance", diagnostics),
                    DaggerfallBaseContent.Boolean(value, "passive", diagnostics), DaggerfallBaseContent.OptionalText(value, "actionId", diagnostics)));
            }

            Dictionary<string, JsonArray> sections = new(StringComparer.Ordinal);
            foreach (string name in SectionNames)
            {
                if (!root.TryGetProperty(name, out JsonElement section)) continue;
                if (section.ValueKind != JsonValueKind.Array) { diagnostics.Add($"{owner} section '{name}' must be an array."); continue; }
                sections.Add(name, JsonNode.Parse(section.GetRawText())!.AsArray());
            }

            float? waterLevel = root.TryGetProperty("waterLevel", out JsonElement water) && water.ValueKind != JsonValueKind.Null
                ? DaggerfallBaseContent.Number(root, "waterLevel", diagnostics)
                : null;
            return new DaggerfallWorldBlockDocument
            {
                Key = key,
                PublishedKey = publishedKey,
                Spatial = spatial,
                Bounds = OptionalBounds(root, "bounds", owner, diagnostics),
                Models = models,
                Doors = doors,
                TransitionDoors = transitions,
                Gates = gates,
                StartMarker = Marker(root, "startMarker", owner, diagnostics),
                StartMarkers = startMarkers,
                EnterMarker = Marker(root, "enterMarker", owner, diagnostics),
                Buildings = buildings,
                InteriorBuilding = interior,
                ClearGround = clear,
                RandomEnemies = enemies,
                WaterLevel = waterLevel,
                AmbientZone = DaggerfallBaseContent.OptionalText(root, "ambientZone", diagnostics),
                Sections = sections,
            };
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException && exception is not DaggerfallContentException)
        {
            diagnostics.Add($"{owner} is malformed: {exception.Message}");
            return null;
        }
    }

    internal static DaggerfallWorldBlockGateState ReadGateState(JsonElement value, string name, DaggerfallContentDiagnostics diagnostics)
    {
        (Vector3[] vertices, Triangle[] triangles) = Collision(DaggerfallBaseContent.Property(value, "collision", diagnostics), name, diagnostics);
        if (triangles.Length == 0) diagnostics.Add($"{name} states no collision.");
        return new(DaggerfallBaseContent.Text(value, "modelId", diagnostics), DaggerfallBaseContent.Text(value, "meshArtifactId", diagnostics),
            RequiredBounds(value, "localBounds", name, diagnostics), vertices, triangles);
    }

    private static (Vector3, Vector3) RequiredBounds(JsonElement value, string property, string owner, DaggerfallContentDiagnostics diagnostics)
    {
        if (OptionalBounds(value, property, owner, diagnostics) is { } bounds) return bounds;
        diagnostics.Add($"{owner} states no {property}.");
        return default;
    }

    /// <summary>Model-local collision: its vertices and the triangles over them.</summary>
    private static (Vector3[] Vertices, Triangle[] Triangles) Collision(JsonElement collision, string name, DaggerfallContentDiagnostics diagnostics)
    {
        Vector3[] vertices = [.. DaggerfallBaseContent.Array(collision, "vertices", diagnostics).Select(vertex => Vector(vertex, name, diagnostics))];
        Triangle[] triangles = [.. DaggerfallBaseContent.Array(collision, "triangles", diagnostics).Select(triangle =>
        {
            int a = DaggerfallBaseContent.Integer(triangle, "firstVertex", diagnostics);
            int b = DaggerfallBaseContent.Integer(triangle, "secondVertex", diagnostics);
            int c = DaggerfallBaseContent.Integer(triangle, "thirdVertex", diagnostics);
            if ((uint)a >= (uint)vertices.Length || (uint)b >= (uint)vertices.Length || (uint)c >= (uint)vertices.Length)
                diagnostics.Add($"{name} has a collision triangle outside its vertices.");
            return new Triangle((uint)Math.Max(a, 0), (uint)Math.Max(b, 0), (uint)Math.Max(c, 0));
        })];
        return (vertices, triangles);
    }

    private static DaggerfallWorldBlockModel ReadModel(JsonElement value, string owner, DaggerfallContentDiagnostics diagnostics)
    {
        string id = DaggerfallBaseContent.Text(value, "id", diagnostics);
        string name = $"{owner} model '{id}'";
        DaggerfallWorldBlockModelAction? action = null;
        if (value.TryGetProperty("action", out JsonElement actionValue) && actionValue.ValueKind != JsonValueKind.Null)
        {
            int modelIndex = DaggerfallBaseContent.Integer(actionValue, "modelIndex", diagnostics);
            int rawIndex = DaggerfallBaseContent.Integer(actionValue, "rawIndex", diagnostics);
            if (modelIndex is < 0 or > ushort.MaxValue || rawIndex is < 0 or > byte.MaxValue)
                diagnostics.Add($"{name} has an action model index outside its source range.");
            action = new(DaggerfallBaseContent.Text(actionValue, "actionId", diagnostics), DaggerfallBaseContent.Text(actionValue, "description", diagnostics),
                (ushort)Math.Clamp(modelIndex, 0, ushort.MaxValue), (byte)Math.Clamp(rawIndex, 0, byte.MaxValue));
        }

        Vector3[] vertices = [];
        Triangle[] triangles = [];
        if (value.TryGetProperty("collision", out JsonElement collision) && collision.ValueKind != JsonValueKind.Null)
            (vertices, triangles) = Collision(collision, name, diagnostics);

        return new DaggerfallWorldBlockModel(id, DaggerfallBaseContent.Text(value, "modelId", diagnostics),
            DaggerfallBaseContent.OptionalText(value, "meshArtifactId", diagnostics), Vector(value, "position", name, diagnostics),
            Rotation(value, "rotation", name, diagnostics))
        {
            BuildingIndex = DaggerfallBaseContent.OptionalInteger(value, "buildingIndex", diagnostics),
            UnresolvedReason = DaggerfallBaseContent.OptionalText(value, "unresolvedReason", diagnostics),
            Action = action,
            DoorId = DaggerfallBaseContent.OptionalText(value, "doorId", diagnostics),
            Bounds = OptionalBounds(value, "bounds", name, diagnostics),
            SamplePoints = value.TryGetProperty("samplePoints", out JsonElement samples) && samples.ValueKind != JsonValueKind.Null
                ? [.. DaggerfallBaseContent.Array(value, "samplePoints", diagnostics).Select(point => Vector(point, name, diagnostics))]
                : [],
            LocalBounds = OptionalBounds(value, "localBounds", name, diagnostics),
            CollisionVertices = vertices,
            CollisionTriangles = triangles,
        };
    }

    private static DaggerfallWorldBlockDoor ReadDoor(JsonElement value, string owner, DaggerfallContentDiagnostics diagnostics)
    {
        string id = DaggerfallBaseContent.Text(value, "id", diagnostics);
        string name = $"{owner} door '{id}'";
        DaggerfallDoorKind kind = DaggerfallBaseContent.Text(value, "kind", diagnostics) switch
        {
            "normal" => DaggerfallDoorKind.Normal,
            "special" => DaggerfallDoorKind.Special,
            string unknown => Invalid(unknown),
        };
        DaggerfallDoorActionSource? action = null;
        if (value.TryGetProperty("action", out JsonElement actionValue) && actionValue.ValueKind != JsonValueKind.Null)
        {
            int axis = DaggerfallBaseContent.Integer(actionValue, "axis", diagnostics);
            int duration = DaggerfallBaseContent.Integer(actionValue, "duration", diagnostics);
            int magnitude = DaggerfallBaseContent.Integer(actionValue, "magnitude", diagnostics);
            int next = DaggerfallBaseContent.Integer(actionValue, "nextObjectOffset", diagnostics);
            int flags = DaggerfallBaseContent.Integer(actionValue, "flags", diagnostics);
            if (axis is < 0 or > byte.MaxValue || duration is < 0 or > ushort.MaxValue || magnitude is < 0 or > ushort.MaxValue || flags is < 0 or > byte.MaxValue)
                diagnostics.Add($"{name} has an action outside its source ranges.");
            action = new((byte)Math.Clamp(axis, 0, byte.MaxValue), (ushort)Math.Clamp(duration, 0, ushort.MaxValue),
                (ushort)Math.Clamp(magnitude, 0, ushort.MaxValue), next, (byte)Math.Clamp(flags, 0, byte.MaxValue));
        }

        return new DaggerfallWorldBlockDoor(id, DaggerfallBaseContent.Text(value, "modelId", diagnostics), Vector(value, "position", name, diagnostics),
            Rotation(value, "rotation", name, diagnostics), kind, DaggerfallBaseContent.Integer(value, "startingLockValue", diagnostics))
        {
            Action = action,
            CollisionBounds = OptionalBounds(value, "collisionBounds", name, diagnostics),
            BuildingIndex = DaggerfallBaseContent.OptionalInteger(value, "buildingIndex", diagnostics),
            Texture = value.TryGetProperty("texture", out JsonElement texture) && texture.ValueKind != JsonValueKind.Null
                ? (DaggerfallBaseContent.Integer(texture, "archive", diagnostics), DaggerfallBaseContent.Integer(texture, "record", diagnostics)) : null,
        };

        DaggerfallDoorKind Invalid(string unknown)
        {
            diagnostics.Add($"{name} has unknown kind '{unknown}'.");
            return DaggerfallDoorKind.Normal;
        }
    }

    private static DaggerfallWorldBlockBuilding ReadBuilding(JsonElement value, DaggerfallContentDiagnostics diagnostics) => new(
        DaggerfallBaseContent.Integer(value, "index", diagnostics),
        DaggerfallBaseContent.Integer(value, "buildingType", diagnostics),
        DaggerfallBaseContent.Integer(value, "factionId", diagnostics),
        DaggerfallBaseContent.Integer(value, "quality", diagnostics),
        DaggerfallBaseContent.Integer(value, "nameSeed", diagnostics),
        DaggerfallBaseContent.Boolean(value, "hasInterior", diagnostics))
        { EntryFrame = DaggerfallBuildingEntryFrame.Read(value) };

    private static Vector3? Marker(JsonElement root, string property, string owner, DaggerfallContentDiagnostics diagnostics) =>
        root.TryGetProperty(property, out JsonElement marker) && marker.ValueKind != JsonValueKind.Null
            ? Vector(marker, "position", $"{owner} {property}", diagnostics)
            : null;

    private static (Vector3, Vector3)? OptionalBounds(JsonElement value, string property, string owner, DaggerfallContentDiagnostics diagnostics)
    {
        if (!value.TryGetProperty(property, out JsonElement bounds) || bounds.ValueKind == JsonValueKind.Null) return null;
        Vector3 minimum = Vector(bounds, "minimum", owner, diagnostics), maximum = Vector(bounds, "maximum", owner, diagnostics);
        if (minimum.X > maximum.X || minimum.Y > maximum.Y || minimum.Z > maximum.Z) diagnostics.Add($"{owner} {property} are not ordered.");
        return (minimum, maximum);
    }

    private static Vector3 Vector(JsonElement owner, string property, string name, DaggerfallContentDiagnostics diagnostics) =>
        Vector(DaggerfallBaseContent.Property(owner, property, diagnostics), $"{name} {property}", diagnostics);

    private static Quaternion Rotation(JsonElement owner, string property, string name, DaggerfallContentDiagnostics diagnostics) =>
        Rotation(DaggerfallBaseContent.Property(owner, property, diagnostics), $"{name} {property}", diagnostics);

    /// <summary>A published right-handed unit rotation, refused unless finite and of unit length.</summary>
    internal static Quaternion Rotation(JsonElement value, string name, DaggerfallContentDiagnostics diagnostics)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add($"{name} must be an object with x, y, z and w.");
            return Quaternion.Identity;
        }

        Quaternion rotation = new(DaggerfallBaseContent.Number(value, "x", diagnostics), DaggerfallBaseContent.Number(value, "y", diagnostics),
            DaggerfallBaseContent.Number(value, "z", diagnostics), DaggerfallBaseContent.Number(value, "w", diagnostics));
        if (!float.IsFinite(rotation.X) || !float.IsFinite(rotation.Y) || !float.IsFinite(rotation.Z) || !float.IsFinite(rotation.W)
            || MathF.Abs(rotation.Length() - 1F) > 1E-3F)
        {
            diagnostics.Add($"{name} must be a finite unit rotation.");
            return Quaternion.Identity;
        }

        return Quaternion.Normalize(rotation);
    }

    internal static Vector3 Vector(JsonElement value, string name, DaggerfallContentDiagnostics diagnostics)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add($"{name} must be an object with x, y and z.");
            return default;
        }

        Vector3 vector = new(DaggerfallBaseContent.Number(value, "x", diagnostics), DaggerfallBaseContent.Number(value, "y", diagnostics),
            DaggerfallBaseContent.Number(value, "z", diagnostics));
        if (!float.IsFinite(vector.X) || !float.IsFinite(vector.Y) || !float.IsFinite(vector.Z)) diagnostics.Add($"{name} must be finite.");
        return vector;
    }
}
