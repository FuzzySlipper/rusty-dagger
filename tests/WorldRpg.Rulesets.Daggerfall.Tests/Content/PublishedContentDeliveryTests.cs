using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Rusty.Engine;
using WorldRpg.Host;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Rulesets.Daggerfall.World;
using WorldRpg.Tests.Support;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// The published classic media as admitted content a caller reads by name.
/// </summary>
/// <remarks>
/// The delivery half of the UI-art work: artifacts are published into the same content tree the
/// product admits, so a consumer resolves one by its content-relative name instead of by a filesystem
/// convention or a hand-kept index. The inventory beside them is generated from the publication, and
/// this checks it against the bytes on disk rather than trusting either side alone.
/// </remarks>
public sealed class PublishedContentDeliveryTests
{
    [Fact]
    public void Reads_a_published_artifact_by_name_from_admitted_content()
    {
        ProductContent content = AdmittedContent();

        // The death screen is the artifact this work started from, and it is reachable by its
        // content-relative name with no filesystem convention in the caller.
        Assert.True(content.TryReadFile("worldrpg/media/ui/screen-death.png", out ProductContentFile screen));
        Assert.NotEmpty(screen.Bytes.ToArray());
        Assert.Equal("worldrpg/media/ui/screen-death.png", Encoding.UTF8.GetString(screen.Path.Span));

        // The images the product already drew are inside the admitted tree too, which is what makes the
        // bundled-path fallback unnecessary rather than merely unfashionable.
        Assert.True(content.TryReadFile("worldrpg/media/ui/hud-chrome-main.png", out ProductContentFile chrome));
        Assert.NotEmpty(chrome.Bytes.ToArray());

        // A name the content does not carry fails as a miss rather than resolving to something else.
        Assert.False(content.TryReadFile("worldrpg/media/ui/screen-no-such-artifact.png", out _));

        // The directory read sees the published group without being told its members: this is what the
        // generated inventory replaces a hand-maintained list with.
        Assert.Contains(content.ReadDirectory("worldrpg/media/ui"), file => Encoding.UTF8.GetString(file.Path.Span) == "worldrpg/media/ui/screen-death.png");
    }

    [Fact]
    public void The_generated_inventory_agrees_with_the_bytes_it_indexes()
    {
        ProductContent content = AdmittedContent();
        JsonElement inventory = JsonDocument.Parse(content.ReadBytes("worldrpg/media/classic-media-inventory.json").ToArray()).RootElement;
        Assert.Equal("daggerfall-import-tool classic-media", inventory.GetProperty("generator").GetString());

        // Every entry the inventory lists is present and hashes to what it says, and every published
        // artifact is listed: an index that drifts from its content is worse than none, because a
        // consumer trusts it.
        HashSet<string> listed = [];
        foreach (JsonElement artifact in inventory.GetProperty("artifacts").EnumerateArray())
        {
            string path = artifact.GetProperty("path").GetString()!;
            byte[] bytes = content.ReadBytes(path).ToArray();
            Assert.Equal(artifact.GetProperty("byteLength").GetInt64(), bytes.Length);
            Assert.Equal(artifact.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
            listed.Add(path);
        }

        // Each content group has its own generated index, so the classic index accounts for the classic
        // group and the character index accounts for the character canvases; the classic index also names the
        // authored UI kit, which the art pack's folder carries beside the manifest describing it. An artifact no index names
        // fails here, which is what makes a hand-written artifact or a dropped entry visible.
        HashSet<string> published = [.. GeneratedContentFiles(content).Concat(ContentFiles(content, DaggerfallUiArt.AuthoredRoot.TrimEnd('/')))
            .Where(path => !path.EndsWith("classic-media-inventory.json", StringComparison.Ordinal)
                && path != DaggerfallUiArt.AuthoredRoot + "ui-authored-assets.json"
                && !path.Contains("/character/", StringComparison.Ordinal)
                && !path.Contains("/cinematics/", StringComparison.Ordinal)
                && !path.Contains("/music/", StringComparison.Ordinal)
                && !path.StartsWith("worldrpg/media/sky/", StringComparison.Ordinal)
                // The travel atlas is its own generated group, indexed by its own inventory.
                && !path.StartsWith("worldrpg/media/atlas", StringComparison.Ordinal))];
        Assert.Equal(published.Order(StringComparer.Ordinal), listed.Order(StringComparer.Ordinal));
        // The published group carries every classic descriptor except audio: the world media publication carries
        // the clips and a location opens them through its audio bundle, so the group carries neither WAV
        // bodies nor a catalog of them. Product-wide sky resources have their own manifest and group below.
        Assert.DoesNotContain(GeneratedContentFiles(content), path => path.StartsWith("worldrpg/media/audio/", StringComparison.Ordinal));
        // Includes the gold piece's icon, the 60 images of the authored UI kit, the spell icon atlas and the targeting and element tiles, and each spell element's
        // missile and impact atlas, and the inventory's magic and coin glints. Every other item's icon is its template's image in the
        // paper-doll publication, a potion's its recipe's bottle among them.
        Assert.Equal(188, listed.Count);

        // The character canvases are admitted content in the same tree: they have their own generated
        // index beside them, and both indexes state the bytes they describe rather than trusting them.
        HashSet<string> characterListed = [];
        GeneratedIndex characters = Index("worldrpg/media/character/character-media-inventory.json");
        foreach (JsonElement artifact in characters.Artifacts)
        {
            // The index states the content-relative name under the same key the classic index uses, so
            // one reader can resolve either group rather than special-casing the key.
            string path = artifact.GetProperty("path").GetString()!;
            byte[] bytes = content.ReadBytes(path).ToArray();
            Assert.Equal(artifact.GetProperty("byteLength").GetInt64(), bytes.Length);
            Assert.Equal(artifact.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
            characterListed.Add(path);
        }

        // The canvases this repository cannot publish are stated in that index too, so a consumer that
        // finds no artifact for a face or a story sprite can tell "not published" from "not readable".
        (string Family, string Kind, string Reason, string[] Files, string Anchor)[] unreachable =
        [
            .. characters.Unreadable.Select(family => (
                family.GetProperty("family").GetString()!,
                family.GetProperty("kind").GetString()!,
                family.GetProperty("reason").GetString()!,
                family.GetProperty("files").EnumerateArray().Select(file => file.GetString()!).ToArray(),
                family.GetProperty("donorAnchor").GetString()!)),
        ];
        Assert.Empty(unreachable);

        HashSet<string> characterPublished = [.. GeneratedContentFiles(content)
            .Where(path => path.StartsWith("worldrpg/media/character/", StringComparison.Ordinal) && !path.EndsWith("character-media-inventory.json", StringComparison.Ordinal)
                && !path.StartsWith(PaperDollGroup, StringComparison.Ordinal))];
        // Every artifact the index names is an admitted file, and the group carries no other: an
        // artifact written without an index entry, or an entry with no artifact, fails here.
        // The escort HUD adds four child faces and binds the 61 faction faces alongside the
        // paper-doll layers and career animation frames; the racial forms add the vampire
        // (VAMP00I0 frames and its SCBG08I0 background) and the were, wolf and boar bodies.
        Assert.Equal(445, characterListed.Count);
        Assert.Equal(326, characters.Artifacts.Count(artifact => artifact.GetProperty("binding").GetString() == "admitted"));
        Assert.Equal(
            [.. characterPublished.Except(characterListed).Order(StringComparer.Ordinal)],
            [.. characterListed.Except(characterPublished).Order(StringComparer.Ordinal)]);

        // The paper doll's worn-item images are their own group under the character media, with their own
        // generated index, which states the bytes it names and names every image the group carries.
        HashSet<string> dollListed = [];
        foreach (JsonElement artifact in Index(PaperDollGroup + "paper-doll-inventory.json").Artifacts)
        {
            string path = artifact.GetProperty("path").GetString()!;
            byte[] bytes = content.ReadBytes(path).ToArray();
            Assert.Equal(artifact.GetProperty("byteLength").GetInt64(), bytes.Length);
            Assert.Equal(artifact.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
            dollListed.Add(path);
        }

        Assert.NotEmpty(dollListed);
        Assert.Equal(
            [.. GeneratedContentFiles(content).Where(path => path.StartsWith(PaperDollGroup, StringComparison.Ordinal) && !path.EndsWith("paper-doll-inventory.json", StringComparison.Ordinal)).Order(StringComparer.Ordinal)],
            [.. dollListed.Order(StringComparer.Ordinal)]);

        // The families this repository cannot read at all are stated with their files and the donor
        // anchor, so a consumer that finds no artifact for one of them can tell "not published" from
        // "not readable" instead of guessing.
        (string Family, string Kind, string Reason, string[] Files, string Anchor)[] unreadable =
        [
            .. inventory.GetProperty("unreadableFamilies").EnumerateArray()
                .Select(family => (
                    family.GetProperty("family").GetString()!,
                    family.GetProperty("kind").GetString()!,
                    family.GetProperty("reason").GetString()!,
                    family.GetProperty("files").EnumerateArray().Select(file => file.GetString()!).ToArray(),
                    family.GetProperty("donorAnchor").GetString()!)),
        ];
        Assert.Equal([".CEL", ".BSS"], unreadable.Select(family => family.Family));
        Assert.Equal(["MAGE.CEL", "ROGUE.CEL", "WARRIOR.CEL"], unreadable.Single(family => family.Family == ".CEL").Files);
        Assert.Equal(["CMPA00I0.BSS", "CMPA01I0.BSS", "CMPA02I0.BSS"], unreadable.Single(family => family.Family == ".BSS").Files);
        Assert.All(unreadable, family => Assert.StartsWith("Assets/Scripts/API/", family.Anchor, StringComparison.Ordinal));
        // The reason says which half is missing: these containers are read here, so the gap is a missing
        // publisher rather than a missing decoder, and the kind names what the file actually carries.
        Assert.Equal(["class-question animation", "compass sprite bank"], unreadable.Select(family => family.Kind).Order(StringComparer.Ordinal));
        Assert.All(unreadable, family =>
        {
            Assert.Contains("no publisher", family.Reason, StringComparison.Ordinal);
            Assert.DoesNotContain("no decoder", family.Reason, StringComparison.Ordinal);
        });

        // The six screens drawn with the palette inside their own file state that conversion fact with
        // its donor anchor, so a consumer can tell why their colours are what they are - and nothing
        // else in the inventory claims a palette it does not carry.
        (string MediaId, string Source, int Scale, string Anchor)[] palettes =
        [
            .. inventory.GetProperty("artifacts").EnumerateArray()
                .Where(entry => entry.TryGetProperty("palette", out _))
                .Select(entry => (
                    entry.GetProperty("mediaId").GetString()!,
                    entry.GetProperty("palette").GetProperty("source").GetString()!,
                    entry.GetProperty("palette").GetProperty("channelScale").GetInt32(),
                    entry.GetProperty("palette").GetProperty("donorAnchor").GetString()!)),
        ];
        Assert.Equal(
            ["screen.character-generation", "screen.death", "screen.pick.02", "screen.prison", "screen.start-menu", "screen.title"],
            palettes.Select(palette => palette.MediaId).Order(StringComparer.Ordinal));
        Assert.All(palettes, palette =>
        {
            Assert.Equal("embedded-in-source-file", palette.Source);
            Assert.Equal(4, palette.Scale);
            Assert.Equal("ImgFile.ReadPalette", palette.Anchor);
        });
    }

    [Fact]
    public void The_generated_sky_manifest_agrees_with_its_own_published_group()
    {
        ProductContent content = AdmittedContent();
        const string manifestPath = "worldrpg/media/sky/manifest.json";
        JsonElement manifest = JsonDocument.Parse(content.ReadBytes(manifestPath).ToArray()).RootElement;

        // The sky producer owns a separate group from classic media: all day-frame, night, cleared and
        // moon entries name a resource in that group, and the group contains no unindexed
        // artifact. Keeping this join here prevents the classic inventory from becoming a catch-all
        // while still making a dropped or hand-written sky file visible.
        JsonElement[] day = [.. manifest.GetProperty("resources").EnumerateArray()];
        JsonElement[] nights = [.. manifest.GetProperty("nightResources").EnumerateArray()];
        JsonElement[] cleared = [.. manifest.GetProperty("clearedResources").EnumerateArray()];
        JsonElement[] moons = [.. manifest.GetProperty("moons").EnumerateArray()];
        Assert.Equal(2, moons.Length);
        Assert.Equal(32 * 64, day.Length);
        Assert.Equal(4, nights.Length);
        Assert.Equal(day.Length + nights.Length, cleared.Length);
        Assert.Equal(32 * 64, manifest.GetProperty("selections").GetArrayLength());
        Assert.Equal(7, manifest.GetProperty("daylightFrameCurve").GetArrayLength());

        HashSet<string> indexed = [];
        foreach (JsonElement resource in day.Concat(nights).Concat(cleared).Concat(moons).Append(manifest.GetProperty("stars")))
        {
            string relativePath = resource.GetProperty("relativePath").GetString()!;
            string path = $"worldrpg/{relativePath}";
            Assert.StartsWith("worldrpg/media/sky/resources/", path, StringComparison.Ordinal);
            Assert.True(indexed.Add(path), $"The sky manifest names '{path}' more than once.");
            byte[] bytes = content.ReadBytes(path).ToArray();
            Assert.Equal(resource.GetProperty("byteLength").GetInt64(), bytes.LongLength);
            Assert.Equal(resource.GetProperty("contentHash").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }

        HashSet<string> published = [.. GeneratedContentFiles(content)
            .Where(path => path.StartsWith("worldrpg/media/sky/", StringComparison.Ordinal)
                && !StringComparer.Ordinal.Equals(path, manifestPath))];
        Assert.Equal(indexed.Order(StringComparer.Ordinal), published.Order(StringComparer.Ordinal));
        Assert.Contains(manifestPath, GeneratedContentFiles(content));

        HashSet<string> selected = [.. manifest.GetProperty("selections").EnumerateArray()
            .Select(selection => selection.GetProperty("resourceId").GetString()!)];
        Assert.Equal(day.Select(resource => resource.GetProperty("id").GetString()!).Order(StringComparer.Ordinal),
            selected.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The character presentation section is the reference record a character or social UI binds. Its
    /// enumeration must match the corpus (#7933 counted the FACE family's canvases from the files), and a
    /// reference it cannot yet resolve must say so rather than looking like a working binding.
    /// </summary>
    [Fact]
    public void The_character_presentation_references_enumerate_their_canvases_and_state_what_is_pending()
    {
        ProductContent content = AdmittedContent();
        JsonElement presentation = JsonDocument.Parse(content.ReadBytes("worldrpg/payloads/daggerfall.imported.json").ToArray())
            .RootElement.GetProperty("characterPresentation");

        // #7933's enumeration: the 17 FACE files supply 221 canvases - 16 files of ten records each plus
        // the 61-cell FACES.CIF grid - and the four NITE files are one canvas each at the shape their
        // length establishes.
        JsonElement[] files = [.. presentation.GetProperty("files").EnumerateArray()];
        JsonElement[] faces = [.. files.Where(file => file.GetProperty("family").GetString() == "FACE")];
        Assert.Equal(17, faces.Length);
        Assert.Equal(221, faces.Sum(file => file.GetProperty("canvasCount").GetInt32()));
        Assert.Equal(4, files.Count(file => file.GetProperty("family").GetString()!.StartsWith("NITE", StringComparison.Ordinal)));
        Assert.All(files.Where(file => file.GetProperty("family").GetString()!.StartsWith("NITE", StringComparison.Ordinal)),
            file => Assert.Equal(1, file.GetProperty("canvasCount").GetInt32()));

        // A file kept unread or unbound states why; a silent omission is what the task forbids.
        Assert.All(files, file =>
        {
            Assert.False(string.IsNullOrWhiteSpace(file.GetProperty("family").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(file.GetProperty("outcome").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(file.GetProperty("reason").GetString()));
        });
        Assert.Contains(files, file => file.GetProperty("outcome").GetString() == "unreferenced");

        // Every published reference states either that a consumer binds it or that it is still pending,
        // with the file and palette it would need, and names the consumer when one binds it.
        JsonElement[] layers = [.. presentation.GetProperty("layers").EnumerateArray()];
        JsonElement[] factionFaces = [.. presentation.GetProperty("faces").EnumerateArray()];
        JsonElement[] childFaces = [.. presentation.GetProperty("childFaces").EnumerateArray()];
        foreach (JsonElement[] references in new[] { layers, factionFaces, childFaces })
        {
            Assert.NotEmpty(references);
            Assert.All(references, reference =>
            {
                // The two states the binding actually has. Checking for a value no code can write would
                // be a tautology, which is what this assertion used to be.
                Assert.Contains(reference.GetProperty("binding").GetString(), new[] { "admitted", "requiredPending" });
                Assert.False(string.IsNullOrWhiteSpace(reference.GetProperty("mediaId").GetString()));
                Assert.False(string.IsNullOrWhiteSpace(reference.GetProperty("sourceFile").GetString()));
                Assert.False(string.IsNullOrWhiteSpace(reference.GetProperty("palette").GetString()));
                Assert.False(string.IsNullOrWhiteSpace(reference.GetProperty("consumer").GetString()));
            });
        }

        // The sheet binds every race's layers; the quest escort HUD also resolves adult, individual
        // faction and child faces. These families now have live consumers rather than pending labels.
        Assert.Equal(200, layers.Length);
        Assert.Equal(61, factionFaces.Length);
        Assert.Equal(4, childFaces.Length);
        foreach (JsonElement[] references in new[] { layers, factionFaces, childFaces })
            Assert.All(references, reference =>
            {
                Assert.Equal("admitted", reference.GetProperty("binding").GetString());
                Assert.Equal("the character sheet and quest escort HUD", reference.GetProperty("consumer").GetString());
            });

        // The three supplied career portraits are what any career's sheet draws, so they are bound by the
        // same consumer, and the careers the corpus depicts no portrait for say so rather than borrowing
        // another class's art.
        JsonElement[] careers = [.. presentation.GetProperty("careers").EnumerateArray()];
        Assert.Equal(3, careers.Length);
        Assert.All(careers, portrait =>
        {
            Assert.Equal("admitted", portrait.GetProperty("binding").GetString());
            Assert.Equal("the character sheet and quest escort HUD", portrait.GetProperty("consumer").GetString());
            // The section states the palette the pixels are really in. A classic animation carries its own,
            // so naming the family's paired palette here would describe colours the portrait does not have -
            // and the generated index, which a consumer resolves the bytes through, states the same fact.
            Assert.StartsWith("embedded-palette-sha256:", portrait.GetProperty("palette").GetString(), StringComparison.Ordinal);
        });
        JsonElement characterIndex = JsonDocument.Parse(
            content.ReadBytes("worldrpg/media/character/character-media-inventory.json").ToArray()).RootElement;
        Dictionary<string, string> painted = [];
        foreach (JsonElement artifact in characterIndex.GetProperty("artifacts").EnumerateArray())
        {
            painted[artifact.GetProperty("mediaId").GetString()!] = artifact.GetProperty("palette").GetString()!;
        }

        // Every reference whose canvas was published states the same palette as the index entry for that
        // canvas: a consumer resolving either record paints the same colours.
        foreach (JsonElement[] references in new[] { layers, factionFaces, childFaces, careers })
        {
            Assert.All(references.Where(reference => painted.ContainsKey(reference.GetProperty("mediaId").GetString()!)), reference =>
            {
                string mediaId = reference.GetProperty("mediaId").GetString()!;
                Assert.Equal(painted[mediaId], reference.GetProperty("palette").GetString());
            });
        }

        Assert.All(factionFaces, face => Assert.True(painted.ContainsKey(face.GetProperty("mediaId").GetString()!)));
        Assert.All(childFaces, face => Assert.True(painted.ContainsKey(face.GetProperty("mediaId").GetString()!)));

        // A supplied file whose canvases could not be published is recorded as unreadable with the
        // refusal that names it - not as a file that read and went unused, which would say the opposite
        // of what the generated media index states about the same bytes.
        JsonElement[] unfiles = [.. files.Where(file => file.GetProperty("outcome").GetString() == "unreadable")];
        Assert.Empty(unfiles);
        Assert.All(unfiles, file =>
        {
            Assert.True(file.GetProperty("canvasCount").GetInt32() > 0);
            Assert.StartsWith("'character.", file.GetProperty("reason").GetString(), StringComparison.Ordinal);
            Assert.Contains(file.GetProperty("path").GetString()!, file.GetProperty("reason").GetString(), StringComparison.Ordinal);
        });

        Assert.Equal(61, presentation.GetProperty("faces").GetArrayLength());
        Assert.Equal(200, presentation.GetProperty("layers").GetArrayLength());
    }

    /// <summary>
    /// The admitted references are the ones the sheet and escort presentations resolve, checked against
    /// the sheet's projection and the escort face definitions: a binding is a claim that a live
    /// consumer draws the canvas, so this is what makes it a fact about the product rather than a label the
    /// producer wrote for itself.
    /// </summary>
    [Fact]
    public void The_admitted_character_references_are_the_ones_the_character_presentations_resolve()
    {
        DaggerfallDefinitions definitions = DaggerfallBaseContent.Read(
            TestPayload.CombinedBytes);
        DaggerfallCharacterPresentationSet set = definitions.CharacterPresentation;
        JsonElement presentation = JsonDocument.Parse(
            TestPayload.CombinedBytes)
            .RootElement.GetProperty("characterPresentation");

        // The consumer is run for every race the catalogs publish, because that is its domain: the player
        // actor declares one race, and binding by that actor alone would leave seven races' layers labelled
        // unclaimed while RequireRace resolves them.
        DaggerfallActorDefinition player = definitions.Actors[definitions.Actors.Keys.Single(id => id.Value == "player")];
        HashSet<string> resolved = [];
        foreach (DaggerfallRaceDefinition race in definitions.Catalogs.Races)
        {
            // The same actor with each published race: what the consumer resolves is the question, and the
            // race is the axis the binding turns on.
            CharacterIdentityPresentation identity = CharacterIdentityPresentation.From(definitions, player with { Race = race.Id })!;
            Assert.Equal(25, identity.Media.Length);
            foreach (string mediaId in identity.Media.Select(medium => medium.MediaId)) resolved.Add(mediaId);
        }

        // Every race's own paper doll, so an admitted layer the sheet cannot resolve and a layer it does
        // resolve but the pack leaves pending both fail here.
        HashSet<string> admittedLayers =
        [
            .. presentation.GetProperty("layers").EnumerateArray()
                .Where(layer => layer.GetProperty("binding").GetString() == "admitted")
                .Select(layer => layer.GetProperty("mediaId").GetString()!),
        ];
        Assert.Equal(200, admittedLayers.Count);
        Assert.Equal(resolved.Order(StringComparer.Ordinal), admittedLayers.Order(StringComparer.Ordinal));

        // A career portrait is bound by the family rule rather than by this pack's one player career: the
        // sheet draws whichever class an actor declares, so every portrait the corpus supplies is admitted -
        // and each career the pack depicts resolves to one of them.
        HashSet<string> admittedPortraits =
        [
            .. presentation.GetProperty("careers").EnumerateArray()
                .Where(career => career.GetProperty("binding").GetString() == "admitted")
                .Select(career => career.GetProperty("mediaId").GetString()!),
        ];
        Assert.Equal(3, admittedPortraits.Count);
        foreach (DaggerfallCareerPortraitDefinition portrait in set.Careers.Values)
        {
            Assert.Contains(portrait.MediaId, admittedPortraits);
        }

        // Escort faces are distinct from the paper doll. Both face families are admitted and resolve
        // to exactly the published definitions the quest HUD selects from.
        foreach (var (section, faces) in new[] { ("faces", set.FactionFaces), ("childFaces", set.ChildFaces) })
        {
            HashSet<string> admittedFaces = [.. presentation.GetProperty(section).EnumerateArray()
                .Where(face => face.GetProperty("binding").GetString() == "admitted")
                .Select(face => face.GetProperty("mediaId").GetString()!)];
            Assert.Equal(faces.Select(face => face.MediaId).Order(StringComparer.Ordinal), admittedFaces.Order(StringComparer.Ordinal));
            Assert.Empty(admittedFaces.Intersect(admittedLayers));
            Assert.All(faces, face => Assert.Equal("the character sheet and quest escort HUD", face.Consumer));
        }
    }

    [Fact]
    public void The_generated_inventory_states_the_media_identity_of_each_published_artifact()
    {
        ProductContent content = AdmittedContent();
        JsonElement inventory = JsonDocument.Parse(content.ReadBytes(DaggerfallUiArt.InventoryPath).ToArray()).RootElement;
        Dictionary<string, (string Path, long ByteLength)> identified = new(StringComparer.Ordinal);
        foreach (JsonElement artifact in inventory.GetProperty("artifacts").EnumerateArray())
        {
            if (!artifact.TryGetProperty("mediaId", out JsonElement mediaId)) continue;
            string path = artifact.GetProperty("path").GetString()!;
            long byteLength = artifact.GetProperty("byteLength").GetInt64();
            Assert.True(identified.TryAdd(mediaId.GetString()!, (path, byteLength)), $"The inventory names '{mediaId}' twice.");
            // Every stated identity resolves to admitted bytes of the stated length under that name.
            Assert.Equal(byteLength, content.ReadBytes(path).Length);
        }

        // The classic UI images, authored skins, every item icon, maps and weapon atlases have
        // stable public identities. The death screen is the artifact this delivery path started from,
        // while the map identities remain available to their named presentation consumers. The classic
        // bitmap fonts are not published: the UI draws every string with its bundled faces.
        Assert.Equal(("worldrpg/media/ui/screen-death.png", 63124L), identified["screen.death"]);
        Assert.Equal("worldrpg/media/ui/window-character-sheet-chrome.png", identified["window.character-sheet.chrome"].Path);
        Assert.Equal("worldrpg/media/ui/window-book-reader.png", identified["window.book.reader"].Path);
        Assert.Equal("worldrpg/media/ui/window-rest-panel.png", identified["window.rest.panel"].Path);
        Assert.Equal("worldrpg/media/ui/window-merchant-cost.png", identified["window.merchant.cost"].Path);
        Assert.Equal("worldrpg/media/ui/window-guild-service.png", identified["window.guild.service"].Path);
        Assert.Equal("worldrpg/media/ui/window-bank-panel.png", identified["window.bank.panel"].Path);
        // The companions the donor composes those screens from are published beside the panels.
        Assert.Equal("worldrpg/media/ui/window-rest-hours-past.png", identified["window.rest.hours-past"].Path);
        Assert.Equal("worldrpg/media/ui/window-rest-hours-remaining.png", identified["window.rest.hours-remaining"].Path);
        Assert.Equal("worldrpg/media/ui/window-guild-member.png", identified["window.guild.member"].Path);
        Assert.Equal("worldrpg/media/ui/window-merchant-buttons-buy.png", identified["window.merchant.buttons.buy"].Path);
        Assert.Equal("worldrpg/media/ui/window-merchant-buttons-identify.png", identified["window.merchant.buttons.identify"].Path);
        Assert.Equal("worldrpg/media/ui/inventory-icons/inventory-icon-gold-piece.png", identified["inventory.icon.gold-piece"].Path);
        Assert.Equal("worldrpg/packs/daggerfall.art-replacements/authored-ui/ui-stone-window-v2.png", identified["ui.stone.window.v2"].Path);
        Assert.Equal("worldrpg/media/maps/map-fmap0i17.png", identified["map.fmap0i17"].Path);
        Assert.DoesNotContain(identified.Keys, id => id.StartsWith("font.", StringComparison.Ordinal));
        Assert.Equal("worldrpg/media/combat/weapon-werecreature-atlas.png", identified["weapon.werecreature"].Path);
        // The group states no audio identity: the world media publication carries the clips. The separate
        // sky group is validated above and does not belong in this count. The gold piece publishes its TEXTURE.216
        // inventory icon; a potion draws its recipe's bottle from the paper-doll publication.
        Assert.DoesNotContain(identified.Keys, id => id.StartsWith("audio.", StringComparison.Ordinal));
        Assert.Equal(188, identified.Count);

        // The identities the group states are the identities the pack publishes for the same images,
        // so a consumer that asks by media name cannot be answered with a different artifact.
        JsonElement classic = JsonDocument.Parse(TestContentFiles.ReadCopy(Path.Combine(TestData.RepositoryRoot, "content/worldrpg/imports/shared/media/classic/manifest.json"))).RootElement;
        Dictionary<string, string> packPaths = [];
        foreach (JsonElement resource in classic.GetProperty("media").GetProperty("resources").EnumerateArray())
            packPaths[resource.GetProperty("id").GetString()!] = resource.GetProperty("relativePath").GetString()!;
        Assert.Equal("media/ui/inventory-icons/inventory-icon-gold-piece.png", packPaths["inventory.icon.gold-piece"]);
        Assert.Equal("media/ui/window-character-sheet-chrome.png", packPaths["window.character-sheet.chrome"]);
        Assert.Equal(
            Path.GetFileName(packPaths["inventory.icon.gold-piece"]),
            Path.GetFileName(identified["inventory.icon.gold-piece"].Path));

        // Every identity both sides name must be the same file, so a republish that moved one side and
        // not the other cannot pass on one sampled row. The committed bundle publication used to trail
        // this group: it named none of the death screen, the five screens that carry their own palette,
        // or the window chrome, and the list of identities it was allowed to trail is gone with the
        // republish that carried them. Nothing trails now, which the empty difference states rather
        // than a list of permitted exceptions that a later republish could quietly satisfy again.
        Assert.Equal(
            [.. identified.Keys.Where(packPaths.ContainsKey).Order(StringComparer.Ordinal)],
            [.. packPaths.Keys.Where(identified.ContainsKey).Order(StringComparer.Ordinal)]);
        Assert.Empty(identified.Keys.Except(packPaths.Keys));
        Assert.All(
            identified.Keys.Where(packPaths.ContainsKey),
            id => Assert.Equal($"worldrpg/{packPaths[id]}", identified[id].Path));
    }

    [Fact]
    public void The_ruleset_admits_every_selected_classic_descriptor_from_public_content()
    {
        // The normalized sidecar is selected content, while the public inventory is the only
        // runtime catalog of bodies. Join them through the ruleset reader, so session composition
        // refuses a moved, missing, or substituted public artifact before a presentation consumer
        // asks for it.
        ProductContent content = AdmittedContent();
        DaggerfallDefinitions definitions = DaggerfallBaseContent.Read(
            DaggerfallBaseContent.Files(content, "daggerfall.base", "worldrpg/packs/daggerfall.base/payload.json",
                content.ReadBytes("worldrpg/packs/daggerfall.base/payload.json")),
            content.ReadBytes("worldrpg/payloads/daggerfall.imported.json"), TestSessions.Data(content));
        DaggerfallSiteProfile inputs = TestSessions.ReadInputs(TestData.RepositoryRoot);
        DaggerfallSiteProfile castle = TestSessions.Assembled(DaggerfallWorldProfileIds.Dungeon(TestSessions.CastleNecromoghan));

        DaggerfallPublishedClassicMedia media = DaggerfallPublishedClassicMedia.Read(TestSessions.Data(content), inputs.ClassicPresentation);
        DaggerfallPublishedClassicMedia castleMedia = DaggerfallPublishedClassicMedia.Read(TestSessions.Data(content), castle.ClassicPresentation);

        Assert.Equal(188, media.Paths.Count);
        JsonElement inventory = JsonDocument.Parse(content.ReadBytes(DaggerfallUiArt.InventoryPath).ToArray()).RootElement;
        Dictionary<string, string> published = inventory.GetProperty("artifacts").EnumerateArray()
            .Where(artifact => artifact.TryGetProperty("mediaId", out _))
            .ToDictionary(artifact => artifact.GetProperty("mediaId").GetString()!, artifact => artifact.GetProperty("path").GetString()!);
        Assert.Equal(published.OrderBy(pair => pair.Key), media.Paths.OrderBy(pair => pair.Key));
        Assert.Equal("worldrpg/media/maps/map-fmap0i17.png", media.Paths["map.fmap0i17"]);
        Assert.Equal("worldrpg/media/combat/weapon-werecreature-atlas.png", media.Paths["weapon.werecreature"]);
        Assert.Equal(media.Paths.OrderBy(pair => pair.Key), castleMedia.Paths.OrderBy(pair => pair.Key));
    }

    [Fact]
    public void The_shared_classic_sidecar_binds_its_audio_cues_to_archive_clips_the_world_media_carries()
    {
        ProductContent content = AdmittedContent();
        // The world media publication's classic sidecar is the record every location's session reads its clips from.
        JsonElement manifest = JsonDocument.Parse(content.ReadBytes("worldrpg/imports/shared/media/classic/manifest.json").ToArray()).RootElement;

        // Each cue states the archive ordinal it was cut from and names a descriptor the world media
        // publication carries under the clips root of its audio bundle.
        Dictionary<string, JsonElement> resources = manifest.GetProperty("media").GetProperty("resources").EnumerateArray()
            .ToDictionary(resource => resource.GetProperty("id").GetString()!, StringComparer.Ordinal);
        JsonElement[] admitted = [.. manifest.GetProperty("audio").EnumerateArray()];
        Assert.Equal(458, admitted.Length);
        Assert.All(admitted, clip =>
        {
            JsonElement resource = resources[clip.GetProperty("mediaId").GetString()!];
            Assert.Equal("audio", resource.GetProperty("kind").GetString());
            string path = resource.GetProperty("relativePath").GetString()!;
            Assert.StartsWith("media/audio/clips/", path, StringComparison.Ordinal);
            Assert.True(TestContentFiles.Exists(Path.Combine(TestData.RepositoryRoot, "content/worldrpg/imports/shared", path)), path);
        });
        Assert.Equal(admitted.Length, resources.Values.Count(resource => resource.GetProperty("kind").GetString() == "audio"));

        // Which archive clip each cue is belongs to the product rather than to the producer that just
        // stated it, so the binding is pinned here as literals: a republish that swapped two identities
        // would move the file and the importer's table together and otherwise stay green.
        (int Ordinal, string MediaId)[] semanticCues =
        [
            (106, "audio.melee.dagger.swing"),
            (108, "audio.melee.hit.1"), (109, "audio.melee.hit.2"), (110, "audio.melee.hit.3"),
            (111, "audio.melee.hit.4"), (112, "audio.melee.hit.5"),
            (81, "audio.magic.cast"), (82, "audio.magic.poison"), (83, "audio.magic.shock"),
            (84, "audio.magic.fire"), (85, "audio.magic.cold"), (405, "audio.player.death"),
            (6, "audio.ambient.crickets"), (63, "audio.dungeon.ambient.01"), (64, "audio.dungeon.ambient.02"),
            (65, "audio.dungeon.ambient.03"), (66, "audio.dungeon.ambient.04"), (67, "audio.dungeon.ambient.05"),
            (68, "audio.dungeon.ambient.06"), (69, "audio.dungeon.ambient.07"), (70, "audio.dungeon.ambient.08"),
            (71, "audio.dungeon.ambient.09"), (72, "audio.dungeon.ambient.10"), (73, "audio.dungeon.ambient.11"),
            (74, "audio.dungeon.ambient.12"), (75, "audio.dungeon.ambient.13"), (76, "audio.dungeon.ambient.14"),
            (348, "audio.ambient.thunder-short"), (349, "audio.ambient.thunder"), (350, "audio.ambient.lightning-roll"),
            (389, "audio.ambient.rain"), (437, "audio.ambient.bird1"), (438, "audio.ambient.bird2"),
        ];
        // Every archive clip is published for numeric quest sounds; named gameplay cues retain
        // their semantic identity instead of receiving a second copy. Source record 5 has no PCM.
        int[] sourceOrdinals = [.. Enumerable.Range(0, 459).Where(ordinal => ordinal != 5).Except(semanticCues.Select(cue => cue.Item1))];
        Assert.Equal(
            semanticCues.Concat(sourceOrdinals.Select(ordinal => (ordinal, $"audio.source.{ordinal}"))).OrderBy(cue => cue.Item1),
            admitted.Select(clip => (clip.GetProperty("sourceRecordOrdinal").GetInt32(), clip.GetProperty("mediaId").GetString()!)).OrderBy(cue => cue.Item1));
    }

    [Fact]
    public void Published_ui_slots_name_admitted_media_and_retain_their_source_digest()
    {
        string root = TestData.RepositoryRoot;
        JsonElement inventory = JsonDocument.Parse(TestContentFiles.ReadCopy(Path.Combine(root, "content/worldrpg/media/classic-media-inventory.json"))).RootElement;

        // A slot is what a consumer binds, so the published inventory has to name one for every UI
        // image the pack carries, together with the media identity and the bytes it was decoded to.
        Dictionary<string, List<(string Path, string Sha256, string MediaId)>> slots = new(StringComparer.Ordinal);
        foreach (JsonElement artifact in inventory.GetProperty("artifacts").EnumerateArray())
        {
            if (!artifact.TryGetProperty("slot", out JsonElement slot)) continue;
            string mediaId = artifact.GetProperty("mediaId").GetString()!;
            Assert.StartsWith("worldrpg/media/ui/", artifact.GetProperty("path").GetString()!, StringComparison.Ordinal);
            Assert.NotEmpty(mediaId);
            if (!slots.TryGetValue(slot.GetString()!, out List<(string Path, string Sha256, string MediaId)>? filled)) slots[slot.GetString()!] = filled = [];
            // One artifact per media identity: a slot may hold several, but the same identity twice
            // would leave a consumer unable to tell which bytes belong to which part.
            Assert.DoesNotContain(filled, entry => entry.MediaId == mediaId);
            filled.Add((artifact.GetProperty("path").GetString()!, artifact.GetProperty("sha256").GetString()!, mediaId));
        }

        Assert.Equal(
            [
                "bank", "book", "characterGeneration", "characterSheet", "death", "guild", "hudChrome", "hudVitalFatigue",
                "hudVitalHealth", "hudVitalMagicka", "inventory", "merchant", "pick", "prison", "rest", "spellIcons", "startMenu", "title",
            ],
            slots.Keys.OrderBy(name => name, StringComparer.Ordinal));

        // A slot names a screen. Where the donor composes a screen from several images, the slot holds
        // every part: a rest dialog without its hour counters, a trade window without its button bars
        // or a guild popup without its member art is a fragment, not the screen the slot names.
        Assert.Equal(3, slots["rest"].Count);
        Assert.Equal(6, slots["merchant"].Count);
        Assert.Equal(2, slots["guild"].Count);
        Assert.Single(slots["book"]);
        Assert.Single(slots["bank"]);
        Assert.Equal(
            ["window.rest.hours-past", "window.rest.hours-remaining", "window.rest.panel"],
            slots["rest"].Select(entry => entry.MediaId).Order(StringComparer.Ordinal));
        Assert.Equal(
            [
                "window.merchant.buttons.buy", "window.merchant.buttons.identify", "window.merchant.buttons.repair",
                "window.merchant.buttons.sell", "window.merchant.buttons.sell-gold", "window.merchant.cost",
            ],
            slots["merchant"].Select(entry => entry.MediaId).Order(StringComparer.Ordinal));
        Assert.Equal(["window.guild.member", "window.guild.service"], slots["guild"].Select(entry => entry.MediaId).Order(StringComparer.Ordinal));

        Assert.Contains("window.book.reader", Media("book"));
        Assert.Contains("window.inventory.chrome", Media("inventory"));
        Assert.Contains("window.bank.panel", Media("bank"));

        // Every published part resolves to delivered bytes that still hash to the recorded digest.
        foreach ((string slot, List<(string Path, string Sha256, string MediaId)> parts) in slots)
        {
            foreach ((string path, string sha256, _) in parts)
            {
                string file = Path.Combine(root, "content", path);
                Assert.True(TestContentFiles.Exists(file), $"Published UI slot '{slot}' names '{path}', which is not part of the delivered content.");
                Assert.Equal(sha256, Convert.ToHexStringLower(SHA256.HashData(TestContentFiles.ReadCopy(file))));
            }
        }

        string[] Media(string slot) => [.. slots[slot].Select(entry => entry.MediaId)];
    }

    /// <summary>
    /// The screens the DOM's own mode table names are the published artifacts it can resolve.
    /// </summary>
    /// <remarks>
    /// The DOM decides which screen a mode shows from a table it owns, and that table is the one place a
    /// screen identity is written in the client. Nothing in the C# suites can execute the DOM, so this
    /// reads the table it ships and holds it to the product's own contract in the three ways that are
    /// checkable from here: the mode names are the ones the product publishes, every screen is one the
    /// inventory delivered, and every delivered screen is either shown by a mode or named by the client as
    /// having none.
    /// <para>
    /// What this does not check is which published screen a mode is bound to, because nothing in the
    /// content states that pairing: the inventory records the screen a slot fills and the mode is a wire
    /// name the ruleset derives, and the two vocabularies differ where the domains do ("dead" against
    /// "death"). Pointing the title mode at some other published screen would leave the title screen
    /// delivered and unselected, which the accounting above fails on; pointing it at one screen while a
    /// second screen takes the first's place is indistinguishable to a reader that only knows both names
    /// exist. Closing that needs an artifact-to-mode statement, which is a decision about the content
    /// rather than a test.
    /// </para>
    /// </remarks>
    [Fact]
    public void The_dom_mode_screen_table_names_published_screens_for_published_modes()
    {
        string source = TestContentFiles.ReadText(Path.Combine(TestData.RepositoryRoot, "src/ui/screens.ts"));
        // The mode is written as the shared constant in one entry and as a literal in the other, so both
        // spellings are read: the point is the pair, not how the client spells the mode in the table.
        (string Mode, string Screen)[] table =
        [
            .. Regex.Matches(source, @"\{\s*mode:\s*(?:'(?<literal>[^']+)'|(?<constant>[A-Za-z_][A-Za-z0-9_]*))\s*,\s*screen:\s*'(?<screen>[^']+)'\s*\}")
                .Select(match => (
                    match.Groups["literal"].Success ? match.Groups["literal"].Value : TitleModeConstant(source, match.Groups["constant"].Value),
                    match.Groups["screen"].Value)),
        ];
        Assert.NotEmpty(table);

        // Every screen the table names is an artifact the published inventory resolves, so a mode cannot
        // name a screen the product never delivered.
        using JsonDocument inventory = JsonDocument.Parse(
            AdmittedContent().ReadBytes("worldrpg/media/classic-media-inventory.json").ToArray());
        // The inventory indexes the sound catalog beside the art, so a screen is an entry that carries
        // both an identity and the slot it fills.
        Dictionary<string, string> slotOf = [];
        foreach (JsonElement artifact in inventory.RootElement.GetProperty("artifacts").EnumerateArray())
        {
            if (artifact.TryGetProperty("mediaId", out JsonElement identity) && identity.ValueKind == JsonValueKind.String
                && artifact.TryGetProperty("slot", out JsonElement slot) && slot.ValueKind == JsonValueKind.String)
            {
                slotOf[identity.GetString()!] = slot.GetString()!;
            }
        }

        // Each screen the table names is one the inventory published, which is what makes the mode's
        // screen arrive at all: a name with no artifact behind it is a mode that shows nothing.
        Assert.All(table, entry =>
        {
            Assert.True(slotOf.TryGetValue(entry.Screen, out string? slot), $"'{entry.Screen}' is not a published screen.");
            Assert.False(string.IsNullOrWhiteSpace(slot));
        });

        // Every screen the product delivers is accounted for: one the table shows, or one the client
        // states has no mode yet. That is what makes a *swap* fail rather than pass on both names existing
        // - pointing the title mode at the prison screen would leave the title screen delivered and
        // selected by nothing, which is exactly the state the mode-less list exists to make deliberate.
        string[] modeLess = [.. Regex.Matches(source, @"MODE_LESS_SCREENS[^=]*=\s*\[(?<items>[^\]]*)\]", RegexOptions.Singleline)
            .SelectMany(match => Regex.Matches(match.Groups["items"].Value, "'(?<screen>[^']+)'"))
            .Select(match => match.Groups["screen"].Value)];
        string[] delivered = [.. slotOf.Keys.Where(identity => identity.StartsWith("screen.", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
        string[] accounted = [.. table.Select(entry => entry.Screen).Concat(modeLess).Order(StringComparer.Ordinal)];
        Assert.Equal(delivered, accounted);

        // The client's whole claim about which modes own a screen and which screen each owns: the four
        // whose screen replaces the HUD rather than joining it, in the order the table lists them. The
        // pairing is pinned as literals the way the mode list already was, because which published screen
        // a mode shows is the client's claim about the product and this is the only place outside the
        // client it is written down. The mode and the inventory's slot name differ where the domains do -
        // the dead mode shows the screen slotted "death" - so this states the pair rather than deriving it.
        Assert.Equal(
            [("title", "screen.title"), ("dead", "screen.death"),
                ("character-generation", "screen.character-generation"), ("character-pick", "screen.pick.02")],
            table);

        // The mode the entry screen is keyed by is stated once on each side rather than written out twice
        // where a rename could miss one.
        Assert.Contains($"TITLE_MODE = '{DaggerfallHudProjection.TitleModeName}'", source, StringComparison.Ordinal);

        // The entry surface shows the character step while a draft is being edited, falling back to
        // title otherwise. Its displayed mode and selected artifact follow that same choice.
        string consumer = TestContentFiles.ReadText(Path.Combine(TestData.RepositoryRoot, "src/ui/entry.ts"));
        Assert.Contains("=== TITLE_MODE", consumer, StringComparison.Ordinal);
        Assert.Contains("root.dataset.mode = mode ?? TITLE_MODE", consumer, StringComparison.Ordinal);
        Assert.Contains("screenForMode(mode ?? TITLE_MODE)", consumer, StringComparison.Ordinal);

        // The action the entry screen sends is the one the product answers, and the wire is one word: a
        // rename on either side leaves the button that does nothing.
        Assert.Contains($"BEGIN_ACTION = '{DaggerfallUiAction.BeginAction}'", source, StringComparison.Ordinal);
    }

    /// <summary>The value a name in the client's table stands for, read from where it is declared.</summary>
    private static string TitleModeConstant(string source, string name)
    {
        Match declared = Regex.Match(source, $@"const {name} = '(?<value>[^']+)'");
        Assert.True(declared.Success, $"'{name}' is used in the table and not declared in the file.");
        return declared.Groups["value"].Value;
    }

    /// <summary>
    /// The refreshed ground cover ships its shells' texture, their shader and a tuft at the bytes it states, and grass
    /// colours for the temperate, mountain and swamp summers alone: the deserts' sand and the winters' snow grow none.
    /// Every other open ground layer of those climates and their winters, and the desert's, has relief; every shell slot
    /// of a remodel finds the relief of the texture a location draws for it, in every climate and season; and each relief
    /// texture is its record's own size, so it lies texel for texel on the surface it lifts.
    /// </summary>
    [Fact]
    public void Refreshed_ground_cover_ships_its_files_grass_for_the_green_summers_alone_and_relief_for_open_ground_and_shells()
    {
        ProductContent content = AdmittedContent();
        const string payloadPath = "worldrpg/packs/daggerfall.art-replacements/payload.json";
        DaggerfallGroundCoverArt cover = DaggerfallArtReplacements.Read(content.ReadBytes(payloadPath), "daggerfall.art-replacements").GroundCover!;

        Assert.All(new[] { cover.Shell, cover.Shader, cover.Tuft }, file =>
            Assert.Equal(file.Sha256, DaggerfallContentHash.Parse(Convert.ToHexStringLower(SHA256.HashData(content.ReadBytes(file.Path).Span)), file.Path)));
        Assert.True(cover.ShellTexels > 0 && cover.ShellTexelsPerMetre > 0);
        Assert.Equal([102, 302, 402], cover.Grass.Keys.Order());
        Assert.All(cover.Grass.Values, grass => Assert.True(grass.Shells.Y > grass.Shells.Z && grass.Tufts.Y > grass.Tufts.Z, "Grass is greener than it is blue."));

        DaggerfallArtReplacements art = DaggerfallArtReplacements.Read(content.ReadBytes(payloadPath), "daggerfall.art-replacements");
        (int, int)[] open = [.. new[] { 2, 102, 103, 302, 303, 402, 403 }.SelectMany(archive => DaggerfallGroundLayers.Records(archive).Take(archive == 402 ? 5 : 4)
            .Where((_, layer) => layer > 0 || !cover.Grass.ContainsKey(archive)))
            .Distinct()];
        Assert.All(open, layer => Assert.True(cover.Relief.ContainsKey(layer), $"Open ground {layer} has no relief."));

        // A shell slot draws the relief of whatever texture the location draws for its classic one.
        DaggerfallClimateGridDefinition climate = TestPayload.Definitions.Grids.Climate;
        string[] shelled = [.. art.Models.Values.SelectMany(model => model.Slots).Where(slot => slot.Shell is not null).Select(slot => slot.Material!).Distinct()];
        Assert.NotEmpty(shelled);
        foreach (string material in shelled)
        {
            string[] part = material.Split('-');
            (int archive, int record) = (int.Parse(part[1], CultureInfo.InvariantCulture), int.Parse(part[2], CultureInfo.InvariantCulture));
            foreach (DaggerfallClimateValueDefinition place in climate.Values.Where(value => value.ClimateBase.Length != 0))
            foreach (DaggerfallClimateSeason season in Enum.GetValues<DaggerfallClimateSeason>())
            {
                int drawn = DaggerfallSiteContent.ExteriorTextureArchive(climate, archive, record, place.Value, place.Value, season);
                Assert.True(cover.Relief.ContainsKey((drawn, record)), $"A shell of {material} draws texture {drawn}-{record} in climate {place.Value}'s {season}, which has no relief.");
            }
        }
        foreach (((int archive, int record), DaggerfallGroundRelief relief) in cover.Relief)
        {
            Assert.True(relief.Tallest is > 0 and <= 1);
            Assert.Equal((art.Surfaces[(archive, record)].Width, art.Surfaces[(archive, record)].Height), (relief.Width, relief.Height));
        }
    }

    /// <summary>
    /// Buildings' relief (#10859) ships with the shader their faces draw it with, at the bytes the set states: house 125's
    /// plaster, quoins and windows, the city wall's stone and the roofs have it in each climate and the winter above it,
    /// each as deep as a few centimetres, every relief file at the bytes it states.
    /// </summary>
    [Fact]
    public void Building_relief_ships_its_shader_and_gives_house_125_the_city_wall_and_the_roofs_depth_in_every_climate_and_winter()
    {
        ProductContent content = AdmittedContent();
        DaggerfallGroundCoverArt cover = DaggerfallArtReplacements.Read(content.ReadBytes("worldrpg/packs/daggerfall.art-replacements/payload.json"),
            "daggerfall.art-replacements").GroundCover!;
        DaggerfallArtFile shader = Assert.IsType<DaggerfallArtFile>(cover.SurfaceShader);
        DaggerfallGroundRelief[] faces = [.. cover.Relief.Values.Where(relief => relief.Depth is not null)];
        Assert.All(faces.Select(relief => relief.File).Append(shader), file =>
            Assert.Equal(file.Sha256, DaggerfallContentHash.Parse(Convert.ToHexStringLower(SHA256.HashData(content.ReadBytes(file.Path).Span)), file.Path)));
        Assert.All(faces, relief => Assert.InRange(relief.Depth!.Value, .005F, .1F));
        // City A's plaster 12, the city walls 17 and the roofs 69, in the temperate summer and the winter above it.
        (int, int)[] expected = [.. new[] { 312, 313, 317, 318, 369, 370 }.SelectMany(archive => new[] { 0, 1 }.Select(record => (archive, record)))];
        Assert.All(expected, record => Assert.True(cover.Relief.TryGetValue(record, out DaggerfallGroundRelief? relief) && relief.Depth is not null,
            $"Texture {record} has no building relief."));
    }

    /// <summary>
    /// The walking test figure ships one rigc-compiled/3 model per view with exactly the pages it names beside it, every
    /// view holding the clips the set states; its four-direction set is the front, back and the profile both ways, and its
    /// eight-direction set adds each three-quarter view with its mirrored twin.
    /// </summary>
    [Fact]
    public void The_people_rig_ships_each_view_with_its_pages_and_clips_and_states_four_and_eight_direction_sets()
    {
        ProductContent content = AdmittedContent();
        DaggerfallPeopleRig rig = DaggerfallArtReplacements.Read(content.ReadBytes("worldrpg/packs/daggerfall.art-replacements/payload.json"),
            "daggerfall.art-replacements").PeopleRig!;
        Assert.Equal(["back", "back34", "front", "front34", "side"], rig.Views.Keys.Order(StringComparer.Ordinal));
        foreach ((string name, DaggerfallPeopleRigView view) in rig.Views)
        {
            using JsonDocument model = JsonDocument.Parse(content.ReadBytes(view.Model.Path).ToArray());
            Assert.Equal("rigc-compiled/3", model.RootElement.GetProperty("spec").GetString());
            Assert.Equal(rig.Clips.Order(StringComparer.Ordinal), model.RootElement.GetProperty("animations").EnumerateArray()
                .Select(clip => clip.GetProperty("name").GetString()!).Order(StringComparer.Ordinal));
            Assert.Equal(view.Pages.Select(page => page.Path).Order(StringComparer.Ordinal), model.RootElement.GetProperty("pages").EnumerateArray()
                .Select(page => $"{Path.GetDirectoryName(view.Model.Path)}/{page.GetProperty("name").GetString()}").Order(StringComparer.Ordinal));
        }
        Assert.Equal("walk", rig.Walk);
        Assert.Equal("idle", rig.Idle);
        Assert.Contains("attention", rig.Clips);
        Assert.Equal(["front", "side", "back", "side"], rig.Directions["4"].Select(direction => direction.View));
        Assert.Equal([0F, 90F, 180F, 270F], rig.Directions["4"].Select(direction => direction.Angle));
        Assert.Equal([false, true, false, false], rig.Directions["4"].Select(direction => direction.Mirror));
        Assert.Equal(["front", "front34", "side", "back34", "back", "back34", "side", "front34"], rig.Directions["8"].Select(direction => direction.View));
        Assert.Equal([0F, 45F, 90F, 135F, 180F, 225F, 270F, 315F], rig.Directions["8"].Select(direction => direction.Angle));
        Assert.Equal([false, true, true, true, false, false, false, false], rig.Directions["8"].Select(direction => direction.Mirror));
    }

    [Fact]
    public void Refreshed_art_states_the_bytes_it_ships_and_stands_in_only_for_published_classic_media()
    {
        ProductContent content = AdmittedContent();
        const string payloadPath = "worldrpg/packs/daggerfall.art-replacements/payload.json";
        JsonElement[] images = [.. JsonDocument.Parse(content.ReadBytes(payloadPath).ToArray()).RootElement
            .GetProperty("artReplacements").GetProperty("images").EnumerateArray()];
        DaggerfallArtReplacements art = DaggerfallArtReplacements.Read(content.ReadBytes(payloadPath), "daggerfall.art-replacements");
        Assert.Equal(images.Length, art.All.Count());

        // Every replacement stands in for an image the classic publication carries, so classic stays its fallback: a
        // paper-doll layer or character image, an inventory icon, or a cell of the spell icon or tile atlas. The paper-doll
        // publication also carries the inventory images of the templates the doll does not draw (`item.A.R`).
        HashSet<string> dollPublication = [.. new[] { "worldrpg/media/character/character-media-inventory.json", PaperDollGroup + "paper-doll-inventory.json" }
            .SelectMany(path => Index(path).Artifacts).Select(artifact => artifact.GetProperty("mediaId").GetString()!)];
        // A design of its own over classic records another item keeps: the flanged mace, the template's refreshedArt.
        string[] designs = ["paper-doll.mace.14", "paper-doll.mace.15"];
        // The escort portraits the character publication also carries fill their own frame, not the doll.
        static bool Portrait(string id) => id.StartsWith("character.faction-face.", StringComparison.Ordinal) || id.StartsWith("character.child-face.", StringComparison.Ordinal);
        HashSet<string> doll = [.. dollPublication.Where(id => !id.StartsWith("item.", StringComparison.Ordinal) && !Portrait(id)), .. designs];
        HashSet<string> classic = [.. dollPublication, .. designs, .. Index("worldrpg/media/classic-media-inventory.json").Artifacts.Select(artifact => artifact.GetProperty("mediaId").GetString()!)];
        Assert.Contains(DaggerfallSpellConstruction.IconAtlasMedia, classic);
        Assert.Contains(DaggerfallSpellConstruction.SelectorAtlasMedia, classic);
        HashSet<string> spellCells = [.. DaggerfallSpellConstruction.RefreshableMedia()];
        Assert.All(art.All, replacement => Assert.True(classic.Contains(replacement.Replaces) || spellCells.Contains(replacement.Replaces), replacement.Replaces));
        Assert.All(art.All, replacement => Assert.Equal($"refreshed.{replacement.Replaces}", replacement.MediaId));
        // Paper-doll replacements are drawn at their own rect in the doll; icons fill their slot.
        Assert.All(art.All, replacement => Assert.Equal(doll.Contains(replacement.Replaces), replacement.Doll is not null));
        Assert.Contains(art.All, replacement => replacement.Replaces.StartsWith("inventory.icon.", StringComparison.Ordinal));
        Assert.Contains(art.All, replacement => spellCells.Contains(replacement.Replaces));
        Assert.All(Enumerable.Range(0, DaggerfallSpellConstruction.SelectorCount), index =>
        {
            Assert.NotNull(art.For(DaggerfallSpellConstruction.TargetMedia(index)));
            Assert.NotNull(art.For(DaggerfallSpellConstruction.ElementMedia(index)));
        });

        // Refreshed clothing is one neutral image per record with the mask of the cloth a dye recolours, refreshed
        // armour or a weapon the classic draws in other metals one bare-steel image with the mask of the steel a metal
        // recolours, and the set states a tint for every classic clothing dye and metal.
        Assert.All(art.All.Where(replacement => replacement.Replaces is var id && id.StartsWith("paper-doll.", StringComparison.Ordinal)
                && (designs.Contains(id) || int.Parse(id.Split('.')[1], CultureInfo.InvariantCulture) is >= 235 and <= 242 || classic.Contains($"{id}.daedric"))),
            replacement => Assert.NotNull(replacement.DyeMask));
        // A held weapon's layer leaves a gap for the doll's hand, so it carries the whole weapon as its icon, on its own doll
        // rect and with its own ground image, dyed as the layer is.
        DaggerfallArtReplacement[] icons = [.. art.All.Where(replacement => replacement.Icon is not null)];
        Assert.Contains(icons, replacement => replacement.Replaces == "paper-doll.234.0");
        Assert.Contains(icons, replacement => replacement.Replaces == "paper-doll.mace.14");
        Assert.Contains(icons, replacement => replacement.Replaces == "paper-doll.433.3");
        Assert.All(icons, replacement =>
        {
            DaggerfallArtReplacement icon = replacement.Icon!;
            Assert.Equal($"{replacement.MediaId}.icon", icon.MediaId);
            Assert.Same(icon, art.ByMediaId(icon.MediaId));
            Assert.NotNull(icon.Doll);
            Assert.NotNull(icon.World);
            Assert.Equal(replacement.DyeMask is null, icon.DyeMask is null);
        });
        Assert.Equal(["adamantium", "aquamarine", "blue", "daedric", "dark-brown", "dwarven", "ebony", "elven", "green", "grey", "iron", "light-brown",
                "mithril", "orcish", "purple", "red", "silver", "white", "yellow"],
            art.Tints.Keys.Order(StringComparer.Ordinal));

        // Each refreshed world effect stands in for a classic effect atlas and draws its classic frames, and the set
        // carries the particle glow.
        JsonElement section = JsonDocument.Parse(content.ReadBytes(payloadPath).ToArray()).RootElement.GetProperty("artReplacements");
        Assert.Equal(16, art.Effects.Count);
        Assert.All(art.Effects.Keys, id => Assert.Contains(id, classic));
        Assert.NotNull(art.EffectGlow);
        // Each sprite mesh stands in for a billboard the world media publishes, so the classic sprite stays its fallback.
        HashSet<string> sprites = [.. JsonDocument.Parse(TestContentFiles.ReadCopy(Path.Combine(TestData.RepositoryRoot, "content/worldrpg/imports/shared/media/dungeon/manifest.json")))
            .RootElement.GetProperty("billboards").EnumerateArray().Select(billboard => billboard.GetProperty("spriteResourceId").GetString()!)];
        Assert.NotEmpty(art.Meshes);
        Assert.All(art.Meshes.Keys, key => Assert.Contains($"sprite/texture-{key.Archive}-{key.Record}", sprites));

        // Every item image a dropped item can stand as has a world PNG, crunched as a world sprite is at two pixels to a
        // classic world pixel of 2.5 cm: an icon is its stated ground height tall, a worn item's doll rect is in doll
        // units of 1 cm, 0.4 of a classic pixel. A worn item's dye mask has one the same size.
        DaggerfallArtReplacement[] items = [.. art.All.Where(replacement => replacement.Replaces.StartsWith("item.", StringComparison.Ordinal)
            || replacement.Replaces.StartsWith("inventory.icon.", StringComparison.Ordinal) || replacement.Replaces.StartsWith("paper-doll.", StringComparison.Ordinal))];
        Assert.All(items, replacement => Assert.True(replacement.World is { } world
            && Math.Abs(world.Height - 2 * (replacement.Ground is { } ground ? ground / .025 : .4 * replacement.Doll!.Height)) <= 1, replacement.MediaId));
        Assert.All(items.Where(replacement => replacement.DyeMask is not null), replacement =>
            Assert.Equal((replacement.World!.Width, replacement.World.Height), (replacement.DyeMask!.World!.Width, replacement.DyeMask.World.Height)));
        Assert.All(art.All.Except(items), replacement => Assert.Null(replacement.World));
        // The renderer admits only 8-bit RGBA PNGs: IHDR's bit depth 8, colour type 6, no interlace.
        Assert.All(items.SelectMany(replacement => new[] { replacement.World, replacement.DyeMask?.World }).OfType<DaggerfallArtWorldImage>(), world =>
            Assert.Equal([8, 6, 0, 0, 0], content.ReadBytes(world.File.Path).Span[24..29].ToArray()));

        // Refreshed walls, floors and ceilings stand in for classic texture records, each an 8-bit RGBA PNG of its stated size,
        // and a window's own glass too, the size of its surface.
        JsonElement[] surfaces = [.. section.GetProperty("surfaces").EnumerateArray()];
        Assert.NotEmpty(surfaces);
        Assert.Equal(surfaces.Length, art.Surfaces.Count);
        Assert.Contains(art.Surfaces.Values, surface => surface.Glass is not null);
        Assert.All(art.Surfaces.Values.SelectMany(surface => new[] { (surface, surface.File), (surface, surface.Glass) }).Where(file => file.Item2 is not null), file =>
        {
            ReadOnlySpan<byte> png = content.ReadBytes(file.Item2!.Path).Span;
            Assert.Equal([8, 6, 0, 0, 0], png[24..29].ToArray());
            Assert.Equal((file.surface.Width, file.surface.Height), (BinaryPrimitives.ReadInt32BigEndian(png[16..20]), BinaryPrimitives.ReadInt32BigEndian(png[20..24])));
        });

        // Refreshed scenery stands in for classic records, each an 8-bit RGBA atlas of its stated size; a sprite that gives light
        // carries an emission map of the same layout.
        JsonElement[] scenery = [.. section.GetProperty("scenery").EnumerateArray()];
        Assert.NotEmpty(scenery);
        Assert.Equal(scenery.Length, art.Scenery.Count);
        Assert.Contains(art.Scenery.Values, sprite => sprite.Emission is not null);
        Assert.All(art.Scenery.Values, sprite =>
        {
            foreach (DaggerfallArtFile file in new[] { sprite.File, sprite.Emission }.OfType<DaggerfallArtFile>())
            {
                ReadOnlySpan<byte> png = content.ReadBytes(file.Path).Span;
                Assert.Equal([8, 6, 0, 0, 0], png[24..29].ToArray());
                Assert.Equal((sprite.Width, sprite.Height), (BinaryPrimitives.ReadInt32BigEndian(png[16..20]), BinaryPrimitives.ReadInt32BigEndian(png[20..24])));
            }
        });

        // A remodel's own textures are 8-bit RGBA PNGs, the only PNG the Engine admits as a texture: any other loads no
        // location that places the model.
        Assert.All(art.Models.Values.SelectMany(model => model.Slots).Select(slot => slot.Texture).OfType<DaggerfallArtFile>(), texture =>
            Assert.Equal([8, 6, 0, 0, 0], content.ReadBytes(texture.Path).Span[24..29].ToArray()));

        // Refreshed people stand in for classic records as one-frame 8-bit RGBA atlases of their stated size.
        JsonElement[] people = [.. section.GetProperty("people").EnumerateArray()];
        Assert.NotEmpty(people);
        Assert.Equal(people.Length, art.People.Count);
        Assert.All(art.People.Values, person =>
        {
            ReadOnlySpan<byte> png = content.ReadBytes(person.File.Path).Span;
            Assert.Single(person.Frames);
            Assert.Equal([8, 6, 0, 0, 0], png[24..29].ToArray());
            Assert.Equal((person.Width, person.Height), (BinaryPrimitives.ReadInt32BigEndian(png[16..20]), BinaryPrimitives.ReadInt32BigEndian(png[20..24])));
        });

        // The payload states the bytes of every refreshed file, and names every file the refreshed media carries.
        JsonElement[] owners = [.. images.SelectMany(image => image.TryGetProperty("icon", out JsonElement icon) ? [image, icon] : new[] { image })
            .SelectMany(image => new[] { "dyeMask", "mask" }.Where(part => image.TryGetProperty(part, out _)).Select(part => image.GetProperty(part)).Prepend(image))];
        JsonElement[] files = [.. owners, .. owners.Where(owner => owner.TryGetProperty("world", out _)).Select(owner => owner.GetProperty("world")),
            .. section.GetProperty("effects").EnumerateArray(), section.GetProperty("effectGlow"), section.GetProperty("effectWisp"),
            .. section.GetProperty("meshes").EnumerateArray().DistinctBy(mesh => mesh.GetProperty("path").GetString()), .. surfaces,
            .. surfaces.Where(surface => surface.TryGetProperty("glass", out _)).Select(surface => surface.GetProperty("glass")),
            .. scenery, .. scenery.Where(sprite => sprite.TryGetProperty("emission", out _)).Select(sprite => sprite.GetProperty("emission")),
            .. people.DistinctBy(person => person.GetProperty("path").GetString()),
            .. new[] { "shell", "shader", "tuft", "surfaceShader" }.Select(file => section.GetProperty("groundCover").GetProperty(file)),
            .. section.GetProperty("groundCover").GetProperty("relief").EnumerateObject().Select(relief => relief.Value),
            .. section.GetProperty("trees").EnumerateObject().SelectMany(tree => new[] { "bark", "leaves", "stone", "mesh" }
                .Where(file => tree.Value.TryGetProperty(file, out _)).Select(file => tree.Value.GetProperty(file)))
                // Trees trimmed alike share a mesh.
                .DistinctBy(file => file.GetProperty("path").GetString()),
            section.GetProperty("treeSnow"),
            // The sea's shader, which the water sheets, the rivers and the far sea draw with, and its ripple and foam maps.
            .. new[] { "shader", "ripples", "foam" }.Select(file => section.GetProperty("sea").GetProperty(file)),
            // The travel map's drops, its land's detail and relief, its contact shadow, and its model for each kind of place and forest.
            .. new[] { "rain", "snow", "detail", "detailNormal", "shadow" }.Select(file => section.GetProperty("travelMap").GetProperty(file)),
            .. section.GetProperty("travelMap").GetProperty("places").EnumerateObject().Select(place => place.Value),
            .. section.GetProperty("travelMap").GetProperty("forests").EnumerateObject().Select(forest => forest.Value),
            .. section.GetProperty("models").EnumerateObject().SelectMany(model => model.Value.GetProperty("slots").EnumerateArray()
                .Where(slot => slot.TryGetProperty("texture", out _)).SelectMany(slot => slot.TryGetProperty("drawn", out JsonElement drawn)
                    ? drawn.EnumerateObject().Select(other => other.Value).Prepend(slot.GetProperty("texture")) : [slot.GetProperty("texture")])
                .Prepend(model.Value))
                .DistinctBy(file => file.GetProperty("path").GetString()),
            // The title scene's layers over the title's own image, the town painting.
            .. new[] { "clouds", "sea", "window", "logo" }.Select(layer => section.GetProperty("titleScene").GetProperty(layer)),
            .. section.GetProperty("peopleRig").GetProperty("views").EnumerateObject()
                .SelectMany(view => view.Value.GetProperty("pages").EnumerateArray().Prepend(view.Value.GetProperty("model"))),
            // Each gsplat townsperson's body and hybrid body, and its colour variants' (#11269); their clips ship in the
            // animations container.
            .. section.GetProperty("splatPeople").GetProperty("characters").EnumerateObject()
                .SelectMany(character => character.Value.TryGetProperty("variants", out JsonElement variants)
                    ? variants.EnumerateArray().Prepend(character.Value) : [character.Value])
                .SelectMany(body => body.TryGetProperty("hybrid", out JsonElement hybrid) ? [body.GetProperty("body"), hybrid] : new[] { body.GetProperty("body") }),
            // Each splat enemy's body in every variant; they share the townspeople's clips.
            .. section.GetProperty("splatEnemies").GetProperty("characters").EnumerateObject()
                .SelectMany(enemy => enemy.Value.GetProperty("bodies").EnumerateObject().Select(body => body.Value)),
            // The towns' street dressing (#11169).
            .. section.GetProperty("townDressing").GetProperty("pieces").EnumerateArray(),
            // The notice board's sheets of parchment (#11138); its wood is the refreshed surfaces already listed.
            .. section.GetProperty("noticeBoard").GetProperty("sheets").EnumerateObject().Select(sheet => sheet.Value),
            // Each coat of arms' banner and shield (#11144).
            .. section.GetProperty("heraldry").EnumerateObject().SelectMany(coat => new[] { coat.Value.GetProperty("banner"), coat.Value.GetProperty("shield") })];
        foreach (JsonElement file in files)
        {
            byte[] bytes = content.ReadBytes(file.GetProperty("path").GetString()!).ToArray();
            Assert.Equal(file.GetProperty("byteLength").GetInt64(), bytes.Length);
            Assert.Equal(file.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }

        Assert.Equal(
            [.. ContentFiles(content, DaggerfallArtReplacements.Folder + "/media").Order(StringComparer.Ordinal)],
            [.. files.Select(file => file.GetProperty("path").GetString()!).Order(StringComparer.Ordinal)]);
    }

    [AnimationsContainerFact]
    public void The_townspeoples_and_enemies_clips_ship_in_the_animations_container_as_the_art_pack_names_them()
    {
        ProductContent content = AdmittedContent();
        JsonElement art = JsonDocument.Parse(content.ReadBytes("worldrpg/packs/daggerfall.art-replacements/payload.json").ToArray()).RootElement
            .GetProperty("artReplacements");
        // The townspeople's clips and the splat enemies', which share some of them, and each own-rig creature's own.
        JsonElement[] clips = [.. new[] { "splatPeople", "splatEnemies" }.SelectMany(section => art.GetProperty(section).GetProperty("clips").EnumerateObject()
                .Concat(art.GetProperty(section).GetProperty("characters").EnumerateObject()
                    .SelectMany(character => character.Value.TryGetProperty("clips", out JsonElement own) ? own.EnumerateObject() : [])))
            .Select(clip => clip.Value).DistinctBy(clip => clip.GetProperty("path").GetString())];
        IReadOnlyDictionary<string, ContentReferenceInfo> shipped = TestDataContainers.Entries(TestDataContainers.Animations);
        // The container holds exactly the clips the pack names, each the bytes it names.
        Assert.Equal([.. shipped.Keys.Order(StringComparer.Ordinal)],
            [.. clips.Select(clip => clip.GetProperty("path").GetString()!).Order(StringComparer.Ordinal)]);
        Assert.All(clips, clip =>
        {
            ContentReferenceInfo entry = shipped[clip.GetProperty("path").GetString()!];
            Assert.Equal(DaggerfallContentHash.Parse(clip.GetProperty("sha256").GetString()!, "the art pack"), entry.Sha256);
            Assert.Equal((ulong)clip.GetProperty("byteLength").GetInt64(), entry.ByteLength);
        });
    }

    private static ProductContent AdmittedContent()
    {
        string contentRoot = Path.Combine(TestData.RepositoryRoot, "content");
        string selected = Path.Combine(contentRoot, "worldrpg");
        ProductContentFile[] files = [.. TestContentFiles.AllFiles(selected)
            .Select(path => new ProductContentFile(
                Encoding.UTF8.GetBytes(Path.GetRelativePath(contentRoot, path).Replace(Path.DirectorySeparatorChar, '/')),
                TestContentFiles.ReadCopy(path)))];
        return new ProductContent(files);
    }

    /// <summary>
    /// Every admitted content-file name in the published group, read through the same directory listing a
    /// consumer would see rather than from the filesystem.
    /// </summary>
    private static IEnumerable<string> GeneratedContentFiles(ProductContent content) => ContentFiles(content, "worldrpg/media");

    private static IEnumerable<string> ContentFiles(ProductContent content, string root) =>
        content.ReadDirectory(root, recursive: true).Select(file => Encoding.UTF8.GetString(file.Path.Span));

    /// <summary>One generated content-group index, parsed, with its entries already checked to be an array.</summary>
    /// <summary>The paper doll's worn-item image group, which carries its own generated index.</summary>
    private const string PaperDollGroup = "worldrpg/media/character/paper-doll/";

    private readonly record struct GeneratedIndex(JsonElement Root, JsonElement[] Artifacts)
    {
        /// <summary>The families whose canvases the producer could not publish, with the reason it gave.</summary>
        internal JsonElement[] Unreadable => [.. Root.GetProperty("unreadableFamilies").EnumerateArray()];
    }

    /// <summary>
    /// Reads one generated index from admitted content. Each publishing group states its own - the
    /// classic media, the character canvases and the score - so the path is supplied rather than assumed.
    /// </summary>
    private static GeneratedIndex Index(string path)
    {
        JsonElement root = JsonDocument.Parse(AdmittedContent().ReadBytes(path).ToArray()).RootElement;
        return new(root, [.. root.GetProperty("artifacts").EnumerateArray()]);
    }
}
