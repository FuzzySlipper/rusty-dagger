using System.Globalization;
using System.Text.Json;
using System.Threading;
using Rusty.Engine;

namespace WorldRpg.Rulesets.Daggerfall.Content;

/// <summary>
/// The published UI art the DOM shows, resolved by media identity through the admitted content
/// group's generated inventory.
/// </summary>
/// <remarks>
/// The bytes are read by name from the derived content (<see cref="DaggerfallData"/>): the generated art from
/// the data container, the authored UI kit from the product's own tracked content at the same paths. The
/// identity is the pack's media id; placement is the publication's (<c>worldrpg/media/...</c>) and is stated
/// by the inventory the publication generated rather than by a hand-kept list here. Nothing about this path
/// stages a copy beside the UI, so a republished artifact reaches the DOM by being republished.
/// </remarks>
internal sealed class DaggerfallUiArt
{
    /// <summary>The published group inventory that names every artifact of the UI content group.</summary>
    internal const string CharacterInventoryPath = "worldrpg/media/character/character-media-inventory.json";
    internal const string InventoryPath = "worldrpg/media/classic-media-inventory.json";

    /// <summary>
    /// The images every session shows, by the pack's own media identity: the mode screen the product
    /// enters and the window chrome the DOM draws. An artifact belongs here when the DOM draws it, so
    /// the group's remaining art - the classic inventory chrome, the HUD chrome, and the numbered
    /// screens and paper-doll layers later tasks add - is indexed by the inventory and read on demand
    /// by whoever draws it, rather than pushed through every session's snapshot.
    /// </summary>
    private static readonly string[] AlwaysShown =
    [
        "screen.death",
        // The supplied screens a mode is shown with. Each carries its own palette in the file, so the
        // published bytes are the ones the classic reader would paint.
        "screen.character-generation",
        "screen.prison",
        "screen.start-menu",
        "screen.title",
        // The spell icon atlas the spellbook and spellmaker draw every spell's icon from, and the targeting and
        // element tiles they show beside a spell.
        "spell.icons",
        "spell.selectors",
    ];

    /// <summary>The full screens a mode or a phase draws whole, each of which refreshed art may paint anew.</summary>
    internal static readonly string[] Screens = ["screen.character-generation", "screen.death", "screen.pick.02", "screen.prison", "screen.title"];

    /// <summary>
    /// Where the publication puts the authored UI kit: in the art pack's folder, though every session draws it whichever
    /// art the player chose. Every artifact under it is delivered: the kit is the skin every screen draws, and the
    /// inventory states which images it has, so no list is kept here.
    /// </summary>
    internal const string AuthoredRoot = DaggerfallArtReplacements.Folder + "/authored-ui/";

    /// <summary>The paper doll's worn-item images, read only when the doll first draws one.</summary>
    internal const string PaperDollInventoryPath = "worldrpg/media/character/paper-doll/paper-doll-inventory.json";

    private readonly DaggerfallData? _content;
    private readonly Dictionary<string, InventoryEntry> _inventory = new(StringComparer.Ordinal);
    private Dictionary<string, InventoryEntry>? _paperDoll;
    private readonly HashSet<string> _delivered = new(StringComparer.Ordinal);
    private readonly List<DaggerfallUiArtImage> _demanded = [];
    private readonly HashSet<string> _refreshed = new(StringComparer.Ordinal);
    private readonly IReadOnlyList<string> _classic = [];

    private static ulong _unseededRevision;

    private DaggerfallUiArt(IReadOnlyList<DaggerfallUiArtImage> images, IReadOnlyList<string> pickScreens, string revision, DaggerfallData content, Dictionary<string, InventoryEntry> inventory,
        HashSet<string> refreshed, IReadOnlyList<string> classic)
        : this(images, pickScreens, revision)
    {
        _content = content;
        _inventory = inventory;
        _refreshed = refreshed;
        _classic = classic;
    }

    private DaggerfallUiArt(IReadOnlyList<DaggerfallUiArtImage> images, IReadOnlyList<string> pickScreens, string revision)
    {
        // A new admitted image block invalidates retained DOM art, including across runtime restarts.
        // Drawn from the Engine's taped NewSeed() so recorded sessions replay with identical revisions.
        Revision = revision;
        Images = images;
        PickScreens = pickScreens;
    }

    private static string NextRevision(IRandomService? random) =>
        (random is null ? Interlocked.Increment(ref _unseededRevision) : DaggerfallGameRandom.NewSeed(random))
            .ToString("x16", CultureInfo.InvariantCulture);

    /// <summary>
    /// The images read on demand since the session began, in the order first drawn. The block grows and is
    /// never trimmed, so a DOM that holds its revision holds every image a projection has named.
    /// </summary>
    internal IReadOnlyList<DaggerfallUiArtImage> Demanded => _demanded;

    /// <summary>The identity of the demanded block as it stands: the publication's revision and its size.</summary>
    internal string DemandedRevision => $"{Revision}.{_demanded.Count}";

    /// <summary>
    /// Reads every named image that this art does not already deliver, from the published inventories.
    /// </summary>
    /// <exception cref="InvalidOperationException">An identity no admitted inventory describes, named.</exception>
    internal void Demand(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        foreach (string id in ids)
        {
            // Art composed without derived content draws nothing, so what a projection demands of it is nothing either.
            if (_delivered.Contains(id) || _content is null) continue;
            if (!_inventory.TryGetValue(id, out InventoryEntry entry))
            {
                _paperDoll ??= ReadInventory(_content, PaperDollInventoryPath);
                if (!_paperDoll.TryGetValue(id, out entry))
                    throw new InvalidOperationException($"Published UI art '{id}' is not described by the admitted content inventories.");
            }

            _demanded.Add(new(id, DataUrl(entry, ReadArtifact(_content, id, entry))) { Smooth = _refreshed.Contains(id) });
            _delivered.Add(id);
        }
    }

    /// <summary>
    /// Reads the classic images composition left unread because the art set draws them anew, for a developer's switch to
    /// classic art; screens that name a classic image afterwards demand it as they draw.
    /// </summary>
    /// <exception cref="InvalidOperationException">One could not be read; the message names it and its file.</exception>
    internal void DemandClassic() => Demand(_classic);

    /// <summary>
    /// The art of a session composed without derived content, which draws no image; a product composition
    /// always carries its derived content.
    /// </summary>
    internal static DaggerfallUiArt None => new([], [], "0000000000000000");

    /// <summary>An empty art publication whose revision is drawn from the Engine's taped seed.</summary>
    internal static DaggerfallUiArt Empty(IRandomService? random = null) => new([], [], NextRevision(random));

    /// <summary>Publication-stable UI-art identity used by a reconnecting DOM to request the current image block.</summary>
    internal string Revision { get; }
    internal IReadOnlyList<string> PickScreens { get; }

    /// <summary>Every resolved image as a data URL, ordered by media identity, with how an authored one is drawn.</summary>
    internal IReadOnlyList<DaggerfallUiArtImage> Images { get; }

    /// <summary>The title drawn as an animated scene, when the art set has one; its layers are read on demand with the title.</summary>
    internal DaggerfallTitleScene? TitleScene { get; private init; }

    /// <summary>The image the title scene lays its layers over: the title's refreshed replacement, the town painting.</summary>
    internal string? TitleTown { get; private init; }

    /// <summary>Reads the title scene's layers when the screens drawn show the town it lays them over, so classic art never reads them.</summary>
    internal void DemandTitleScene(IEnumerable<string> drawnScreens)
    {
        if (TitleScene is { } scene && drawnScreens.Contains(TitleTown, StringComparer.Ordinal)) Demand(scene.Images.Select(image => image.MediaId));
    }

    /// <summary>
    /// Reads the published UI art this session shows. <paramref name="itemIcons"/> are the inventory
    /// icon identities the content pack names for its items, <paramref name="characterIcons"/> the
    /// portraits the HUD selects and <paramref name="panelArt"/> the art a panel lays out by identity -
    /// the travel map's world and region canvases; the rest is what this presentation always draws.
    /// <paramref name="replacements"/>' images are indexed beside the published ones and read on demand. A classic image
    /// <paramref name="drawnAnew"/> answers the art set draws anew is described but not read: refreshed art never draws it,
    /// and <see cref="DemandClassic"/> reads it when classic art is asked for.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A needed identity is absent from the inventory, or admitted content does not carry the bytes the
    /// inventory describes; the message names the artifact so the producer/consumer disagreement is
    /// visible rather than a blank image at runtime.
    /// </exception>
    internal static DaggerfallUiArt Read(DaggerfallData content, IEnumerable<string> itemIcons, IEnumerable<string>? characterIcons = null, IEnumerable<string>? panelArt = null,
        DaggerfallArtReplacements? replacements = null, Func<string, bool>? drawnAnew = null, IRandomService? random = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(itemIcons);
        Dictionary<string, InventoryEntry> inventory = ReadInventory(content, InventoryPath);
        string[] portraits = characterIcons?.Distinct(StringComparer.Ordinal).ToArray() ?? [];
        // The character inventory also supplies the bodies the paper doll demands.
        if (portraits.Length > 0)
            foreach (var entry in ReadInventory(content, CharacterInventoryPath))
                if (!inventory.TryAdd(entry.Key, entry.Value)) throw new InvalidOperationException($"Published UI art repeats media '{entry.Key}' across inventories.");
        string[] pickScreens = inventory.Where(entry => entry.Value.Slot == "pick").Select(entry => entry.Key).Order(StringComparer.Ordinal).ToArray();
        if (pickScreens.Length == 0 || !pickScreens.Contains("screen.pick.02", StringComparer.Ordinal))
            throw new InvalidOperationException("The published pick slot must supply screen.pick.02.");
        string[] authored = inventory.Where(entry => entry.Value.Path.StartsWith(AuthoredRoot, StringComparison.Ordinal))
            .Select(entry => entry.Key).ToArray();
        // The refreshed images are indexed first, as the identities read below may name them (refreshed icons).
        HashSet<string> refreshed = new(StringComparer.Ordinal);
        foreach (DaggerfallArtImage image in replacements?.Images ?? [])
        {
            if (!inventory.TryAdd(image.MediaId, new InventoryEntry(image.Path, image.ByteLength, null, null)))
                throw new InvalidOperationException($"Refreshed art '{image.MediaId}' repeats a published media identity.");
            refreshed.Add(image.MediaId);
        }
        // The refreshed effect atlases the item lists draw their glints from.
        foreach (DaggerfallEffectArt effect in replacements?.Effects.Values ?? [])
        {
            string id = DaggerfallArtReplacements.EffectMediaId(effect.Replaces);
            if (!inventory.TryAdd(id, new InventoryEntry(effect.Path, effect.ByteLength, null, null)))
                throw new InvalidOperationException($"Refreshed effect '{id}' repeats a published media identity.");
            refreshed.Add(id);
        }
        List<DaggerfallUiArtImage> images = [];
        List<string> classic = [];
        foreach (string id in AlwaysShown.Concat(authored).Concat(pickScreens).Concat(itemIcons).Concat(portraits).Concat(panelArt ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!inventory.TryGetValue(id, out InventoryEntry entry))
            {
                throw new InvalidOperationException($"Published UI art '{id}' is not described by the admitted content inventory '{InventoryPath}'.");
            }

            if (drawnAnew?.Invoke(id) == true) { classic.Add(id); continue; }
            images.Add(new(id, DataUrl(entry, ReadArtifact(content, id, entry)), entry.Display) { Smooth = refreshed.Contains(id) });
        }

        DaggerfallUiArt art = new(images, pickScreens, NextRevision(random), content, inventory, refreshed, classic)
        {
            TitleScene = replacements?.TitleScene, TitleTown = replacements?.TitleScene is null ? null : replacements.For("screen.title")?.MediaId,
        };
        art._delivered.UnionWith(images.Select(image => image.Id));
        return art;
    }

    /// <summary>Reads the generated inventory by name and indexes it by the media identity it states.</summary>
    private static Dictionary<string, InventoryEntry> ReadInventory(DaggerfallData content, string inventoryPath)
    {
        byte[] bytes = ReadAdmittedFile(content, inventoryPath);
        Dictionary<string, InventoryEntry> entries = new(StringComparer.Ordinal);
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("artifacts", out JsonElement artifacts) || artifacts.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException($"The admitted content inventory '{InventoryPath}' is not the published shape.");
            }

            foreach (JsonElement artifact in artifacts.EnumerateArray())
            {
                if (!artifact.TryGetProperty("mediaId", out JsonElement mediaIdElement) || mediaIdElement.ValueKind != JsonValueKind.String) continue;
                string mediaId = mediaIdElement.GetString()!;
                string path = artifact.GetProperty("path").GetString()!;
                long byteLength = artifact.GetProperty("byteLength").GetInt64();
                if (string.IsNullOrWhiteSpace(mediaId) || string.IsNullOrWhiteSpace(path) || byteLength <= 0)
                {
                    throw new InvalidOperationException($"The admitted content inventory states media '{mediaId}' without a usable path or length.");
                }

                DaggerfallUiArtDisplay? display = artifact.TryGetProperty("display", out JsonElement drawn) && drawn.ValueKind != JsonValueKind.Null ? ReadDisplay(mediaId, drawn) : null;
                if (!entries.TryAdd(mediaId, new InventoryEntry(path, byteLength, artifact.TryGetProperty("slot", out var slot) ? slot.GetString() : null, display)))
                {
                    throw new InvalidOperationException($"The admitted content inventory names media '{mediaId}' twice.");
                }
            }
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"The admitted content inventory '{InventoryPath}' is not valid JSON: {exception.Message}", exception);
        }

        return entries;
    }

    /// <summary>Reads how the publication says an authored image is drawn; a malformed statement names the artifact.</summary>
    private static DaggerfallUiArtDisplay ReadDisplay(string mediaId, JsonElement drawn)
    {
        static int[]? Ints(JsonElement parent, string name, int count) =>
            parent.TryGetProperty(name, out JsonElement values)
                ? values.ValueKind == JsonValueKind.Array && values.GetArrayLength() == count
                    ? values.EnumerateArray().Select(value => value.GetInt32()).ToArray()
                    : throw new FormatException(name)
                : null;
        try
        {
            double scale = drawn.GetProperty("scale").GetDouble();
            if (!double.IsFinite(scale) || scale <= 0) throw new FormatException("scale");
            return new DaggerfallUiArtDisplay(scale, Ints(drawn, "slice", 4), Ints(drawn, "hotspot", 2));
        }
        catch (Exception exception) when (exception is FormatException or InvalidOperationException or KeyNotFoundException)
        {
            throw new InvalidOperationException($"The admitted content inventory states an unreadable display for media '{mediaId}': {exception.Message}", exception);
        }
    }

    /// <summary>Reads one published artifact by the name the inventory states, and refuses a length that disagrees with it.</summary>
    private static byte[] ReadArtifact(DaggerfallData content, string mediaId, InventoryEntry entry)
    {
        byte[] bytes;
        try
        {
            bytes = ReadAdmittedFile(content, entry.Path);
        }
        catch (Exception exception) when (exception is InvalidOperationException or FileNotFoundException or EngineCallException)
        {
            throw new InvalidOperationException($"Published UI art '{mediaId}' could not be read from admitted content at '{entry.Path}': {exception.Message}", exception);
        }

        // An authored original is the product's own tracked file, so its bytes are the authority and the length the
        // import recorded is not checked against them: a changed original makes the data container stale (it is an
        // importer revision input) and the product says so, rather than failing here.
        if (bytes.LongLength != entry.ByteLength && !entry.Path.StartsWith(AuthoredRoot, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Published UI art '{mediaId}' at '{entry.Path}' is {bytes.LongLength} bytes where the inventory states {entry.ByteLength}.");
        }

        return bytes;
    }

    /// <summary>The image as a data URL, typed by its file: refreshed art is WebP, the published art PNG.</summary>
    private static string DataUrl(InventoryEntry entry, byte[] bytes) =>
        $"data:image/{(entry.Path.EndsWith(".webp", StringComparison.Ordinal) ? "webp" : "png")};base64,{Convert.ToBase64String(bytes)}";

    /// <summary>Reads one published file by name.</summary>
    private static byte[] ReadAdmittedFile(DaggerfallData content, string path) => content.ReadBytes(path).ToArray();

    private readonly record struct InventoryEntry(string Path, long ByteLength, string? Slot, DaggerfallUiArtDisplay? Display);
}

/// <summary>One delivered image: its media identity, its bytes as a data URL, and how an authored image is drawn.</summary>
/// <param name="Smooth">Whether the image is refreshed art, drawn smoothed; classic art keeps its pixels square.</param>
internal sealed record DaggerfallUiArtImage(string Id, string Image, DaggerfallUiArtDisplay? Display = null)
{
    internal bool Smooth { get; init; }
}

/// <summary>
/// How the DOM draws an authored image, as its author stated it: CSS pixels per image pixel at UI scale 1,
/// the 9-slice insets (top, right, bottom, left) and a cursor hotspot (x, y), both in image pixels.
/// </summary>
internal sealed record DaggerfallUiArtDisplay(double Scale, IReadOnlyList<int>? Slice, IReadOnlyList<int>? Hotspot);
