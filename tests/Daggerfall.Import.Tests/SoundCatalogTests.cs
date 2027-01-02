using System.Buffers.Binary;
using System.Text;
using Daggerfall.Import.Arena2;
using Daggerfall.Import.Normalization;
using Daggerfall.Import.Normalized;
using Daggerfall.Import.Publication;
using Xunit;

namespace Daggerfall.Import.Tests;

/// <summary>The importer-side catalog of the numeric sound archive and the artifacts its references name.</summary>
public sealed class SoundCatalogTests
{
    [CorpusFact]
    public void Catalogues_every_numeric_clip_in_the_archives_own_order()
    {
        SoundArchive archive = RepositoryArchive();
        DaggerfallSoundCatalog catalog = DaggerfallSoundCatalogBuilder.Build(archive, Admissions());
        catalog.Validate();

        // Measured: the archive carries four hundred and fifty-nine numeric records, and the catalog is
        // the archive's own directory order because that ordinal is the identity a consumer keeps.
        Assert.Equal(459, archive.Count);
        Assert.Equal(459, catalog.Clips.Count);
        Assert.Equal(Enumerable.Range(0, 459), catalog.Clips.Select(clip => clip.Ordinal));
        Assert.Equal(catalog.Clips.Select(clip => clip.Ordinal), catalog.Clips.Select(clip => clip.Ordinal).Order());

        // Every clip carries a numeric identity and a stated reason, and the seven the product publishes
        // are admitted while the rest say they have no consumer rather than being absent.
        // The numeric identity is not unique in this archive: four hundred and fifty-nine records carry
        // four hundred and fifty-eight distinct numbers, so exactly one number appears twice. That is
        // why the catalog's stable identity is the ordinal and the numeric id is carried beside it -
        // a consumer keying on the number would have one collision it could not resolve.
        Assert.Equal(458, catalog.Clips.Select(clip => clip.NumericId).Distinct().Count());
        Assert.Single(catalog.Clips.GroupBy(clip => clip.NumericId), group => group.Count() == 2);
        Assert.All(catalog.Clips, clip => Assert.False(string.IsNullOrWhiteSpace(clip.Reason)));
        Assert.Equal(7, catalog.Clips.Count(clip => clip.Disposition == DaggerfallSoundClipDisposition.Admitted));
        Assert.Equal(451, catalog.Clips.Count(clip => clip.Disposition == DaggerfallSoundClipDisposition.ReadableNoConsumer));

        // One record of the four hundred and fifty-nine carries no sample bytes at all, and it is the
        // case the task asks to be explicit rather than omitted: the catalog states it, names why, and
        // still counts it, so the archive cannot lose a clip without the count changing.
        DaggerfallSoundClip unsupported = Assert.Single(catalog.Clips, clip => clip.Disposition == DaggerfallSoundClipDisposition.Unsupported);
        Assert.Equal(0, unsupported.ByteLength);
        Assert.Contains("no sample bytes", unsupported.Reason, StringComparison.Ordinal);
        Assert.Equal(459, catalog.Clips.Count);

        // The media identity is the machine-readable half of an admission, and it is present exactly
        // when a published artifact carries the clip: a consumer asks the content store for a name, so
        // an admission that named one only inside a sentence would not be a reference it could follow.
        Assert.Equal("audio.melee.dagger.swing", catalog.Clips[106].MediaId);
        Assert.Equal("audio.melee.hit.5", catalog.Clips[112].MediaId);
        Assert.Equal("audio.player.death", catalog.Clips[405].MediaId);
        Assert.All(catalog.Clips.Where(clip => clip.Disposition != DaggerfallSoundClipDisposition.Admitted), clip => Assert.Null(clip.MediaId));
        Assert.All(catalog.Clips.Where(clip => clip.Disposition == DaggerfallSoundClipDisposition.Admitted),
            clip => Assert.Contains(clip.MediaId!, clip.Reason, StringComparison.Ordinal));

        // The donor's own names are the usage candidates, transcribed from its clip enum: three
        // hundred and seventy-three of the four hundred and fifty-nine clips are named there, and the
        // seven this product publishes are named differently on purpose - the donor's 'SwingHighPitch'
        // is published as 'audio.melee.dagger.swing', so both the original name and the product's
        // identity are carried rather than one replacing the other.
        // The donor's enum has three hundred and seventy-four named entries and one of them is 'None',
        // which is not a clip at all, so the table carries three hundred and seventy-three.
        Assert.Equal(373, DaggerfallSoundNames.Count);
        Assert.Equal("SwingHighPitch", catalog.Clips[106].UsageCandidate);
        Assert.Equal("Hit1", catalog.Clips[108].UsageCandidate);
        Assert.Equal("Hit5", catalog.Clips[112].UsageCandidate);
        Assert.Equal("WoodElfMalePain1", catalog.Clips[405].UsageCandidate);

        // The record with no sample bytes is the one the donor itself marks as invalid, which is what
        // makes its disposition a fact about the archive rather than a shortcoming of this reader.
        Assert.Equal("Invalid", unsupported.UsageCandidate);
        Assert.Equal(5, unsupported.Ordinal);
        Assert.Contains("'Invalid'", unsupported.Reason, StringComparison.Ordinal);

        // A representative clip decodes to samples, which is what "readable" has to mean rather than a
        // record that merely exists in the directory.
        Arena2PcmClip swing = archive.GetClip(106);
        Assert.False(swing.PcmUnsigned8.IsEmpty);
        Assert.NotEmpty(archive.CreateWave(106));

        // The catalog is deterministic: the same archive catalogues the same way twice.
        DaggerfallSoundCatalog again = DaggerfallSoundCatalogBuilder.Build(archive, Admissions());
        Assert.Equal(
            catalog.Clips.Select(clip => (clip.Ordinal, clip.NumericId, clip.ByteLength, clip.Disposition, clip.UsageCandidate, clip.MediaId)),
            again.Clips.Select(clip => (clip.Ordinal, clip.NumericId, clip.ByteLength, clip.Disposition, clip.UsageCandidate, clip.MediaId)));
    }

    /// <summary>
    /// The reference closure: every admitted catalog entry names the artifact the publication emitted
    /// for it, the world media delivers that artifact, and the product-wide group publishes no audio.
    /// </summary>
    [CorpusAndGeneratedContentFact]
    public void Every_admitted_clip_is_carried_by_the_artifact_the_publication_emitted()
    {
        SoundArchive archive = RepositoryArchive();
        Arena2ClassicMediaPublication publication = PublishFromCorpus();
        DaggerfallSoundCatalog catalog = DaggerfallSoundCatalogBuilder.Build(archive, publication.SoundAdmissions);

        // The admitted set is the publication's own audio manifests, so these two records of the same
        // fact cannot drift: an entry the catalog calls admitted is one the publication emitted.
        DaggerfallSoundClip[] admitted = [.. catalog.Clips.Where(clip => clip.Disposition == DaggerfallSoundClipDisposition.Admitted)];
        // Retain the original melee/death closure as further concrete consumers are admitted.
        // The complete closure below follows the publication's current audio manifests.
        foreach (int ordinal in new[] { 106, 108, 109, 110, 111, 112, 405 })
            Assert.Contains(admitted, clip => clip.Ordinal == ordinal);
        Assert.Equal(
            publication.Audio.Select(audio => (audio.SourceRecordOrdinal, audio.MediaId)).OrderBy(entry => entry.SourceRecordOrdinal),
            admitted.Select(clip => (clip.Ordinal, clip.MediaId!)).OrderBy(entry => entry.Item1));

        // Which clip is which cue is the product's decision rather than the producer's convenience, so
        // the binding is also pinned against this test's own literals: a consistent republish that
        // swapped two identities would move the table and the artifacts together and stay green here
        // and everywhere else.
        foreach (DaggerfallSoundAdmission admission in Admissions())
            Assert.Equal(admission.MediaId, Assert.Single(admitted, clip => clip.Ordinal == admission.Ordinal).MediaId);

        // AmbientEffectsPlayer uses the enum values as archive ordinals, while the magic caster
        // passes numeric sound IDs through SoundReader. The emitted manifests retain both so a
        // downstream lookup cannot accidentally play ordinal 349 (storm thunder) for numeric ID 349
        // (the magic cast record at ordinal 81).
        Dictionary<string, (int Ordinal, uint NumericId)> ambient = new(StringComparer.Ordinal)
        {
            ["audio.ambient.rain"] = (389, 385),
            ["audio.ambient.crickets"] = (6, 375),
            ["audio.ambient.bird1"] = (437, 300),
            ["audio.ambient.bird2"] = (438, 301),
            ["audio.ambient.thunder-short"] = (348, 92),
            ["audio.ambient.thunder"] = (349, 93),
            ["audio.ambient.lightning-roll"] = (350, 94),
            ["audio.dungeon.ambient.01"] = (63, 331), ["audio.dungeon.ambient.02"] = (64, 332),
            ["audio.dungeon.ambient.03"] = (65, 333), ["audio.dungeon.ambient.04"] = (66, 334),
            ["audio.dungeon.ambient.05"] = (67, 335), ["audio.dungeon.ambient.06"] = (68, 336),
            ["audio.dungeon.ambient.07"] = (69, 337), ["audio.dungeon.ambient.08"] = (70, 338),
            ["audio.dungeon.ambient.09"] = (71, 339), ["audio.dungeon.ambient.10"] = (72, 340),
            ["audio.dungeon.ambient.11"] = (73, 341), ["audio.dungeon.ambient.12"] = (74, 342),
            ["audio.dungeon.ambient.13"] = (75, 343), ["audio.dungeon.ambient.14"] = (76, 344),
        };
        foreach (KeyValuePair<string, (int Ordinal, uint NumericId)> entry in ambient)
        {
            ClassicAudioManifest source = Assert.Single(publication.Audio, clip => clip.MediaId == entry.Key);
            Assert.Equal(entry.Value.Ordinal, source.SourceRecordOrdinal);
            Assert.Equal(entry.Value.NumericId, source.SourceNumericId);
            Assert.Equal(entry.Value.Ordinal, Assert.Single(admitted, clip => clip.MediaId == entry.Key).Ordinal);
        }
        Assert.Equal(81, publication.Audio.Single(clip => clip.MediaId == "audio.magic.cast").SourceRecordOrdinal);
        Assert.Equal(349U, publication.Audio.Single(clip => clip.MediaId == "audio.magic.cast").SourceNumericId);

        foreach (DaggerfallSoundClip clip in admitted)
        {
            // The reference a consumer follows, followed to the end: clip ordinal -> media id -> one
            // emitted artifact -> the samples the archive holds for that ordinal.
            NormalizedMediaDescriptor resource = Assert.Single(publication.MediaManifest.Resources, value => value.Id == clip.MediaId);
            ImportPublicationArtifact artifact = Assert.Single(publication.Artifacts, value => value.RelativePath == resource.RelativePath);
            Assert.Equal(resource.ContentDigest, artifact.ContentHash);
            Assert.Equal(resource.ByteLength, artifact.Bytes.Length);

            // The catalog states the sample bytes the archive holds for the clip, and the artifact is
            // that many bytes inside a 44-byte WAV container, so the two are checked against each
            // other's content rather than against a count that happens to agree.
            Assert.Equal(clip.ByteLength + 44, artifact.Bytes.Length);
            AssertWave(artifact.Bytes.Span);
            Assert.True(artifact.Bytes.Span[44..].SequenceEqual(archive.GetClip(clip.Ordinal).PcmUnsigned8.Span));

            // The world media delivers that same artifact under its publication-relative name, below the
            // clips root its audio bundle declares.
            Assert.Equal(artifact.Bytes.ToArray(), ImportedContent.Read("worldrpg/imports/shared/" + resource.RelativePath));
        }

        // The classic media group carries neither clips nor a catalog of them: the world media carries the
        // clips the session opens, and nothing at runtime reads the catalog.
        Assert.DoesNotContain(TestDataContainers.Entries(TestDataContainers.Data).Keys, path => path.StartsWith("worldrpg/media/audio/", StringComparison.Ordinal));
    }

    /// <summary>
    /// A catalog that breaks its own invariants is refused by the record, not only by the builder, so a
    /// catalog assembled any other way cannot carry an ordinal order or an admission the archive denies.
    /// </summary>
    [CorpusFact]
    public void Refuses_a_catalog_that_breaks_its_invariants()
    {
        DaggerfallSoundCatalog catalog = DaggerfallSoundCatalogBuilder.Build(RepositoryArchive(), Admissions());
        catalog.Validate();

        // Ordinals that are not the archive's own order would silently repoint every stored reference.
        Assert.Throws<InvalidOperationException>(() => (catalog with { Clips = [.. catalog.Clips.Skip(1), catalog.Clips[0]] }).Validate());

        // Two clips naming one artifact: the builder refuses to produce this closure, and the record
        // refuses to carry it.
        DaggerfallSoundClip[] aliased = [.. catalog.Clips];
        aliased[108] = aliased[108] with { MediaId = "audio.melee.dagger.swing" };
        Assert.Throws<InvalidOperationException>(() => (catalog with { Clips = aliased }).Validate());

        // An admitted clip that states no samples.
        DaggerfallSoundClip[] empty = [.. catalog.Clips];
        empty[106] = empty[106] with { ByteLength = 0 };
        Assert.Throws<InvalidOperationException>(() => (catalog with { Clips = empty }).Validate());
    }

    /// <summary>
    /// A closure that could not be published is refused where it is stated rather than published as a
    /// reference to nothing: an ordinal the archive does not carry, one clip admitted twice, one media
    /// identity claimed by two clips, and the archive's sample-less record.
    /// </summary>
    [CorpusFact]
    public void Refuses_an_admitted_closure_that_could_not_be_published()
    {
        SoundArchive archive = RepositoryArchive();

        Assert.Throws<ArgumentOutOfRangeException>(() => DaggerfallSoundCatalogBuilder.Build(archive, [new(archive.Count, "audio.melee.dagger.swing")]));
        Assert.Throws<ArgumentOutOfRangeException>(() => DaggerfallSoundCatalogBuilder.Build(archive, [new(-1, "audio.melee.dagger.swing")]));
        Assert.Throws<ArgumentNullException>(() => DaggerfallSoundCatalogBuilder.Build(archive, [null!]));
        Assert.Throws<ArgumentException>(() => DaggerfallSoundCatalogBuilder.Build(archive, [new(106, " ")]));
        Assert.Throws<ArgumentException>(() => DaggerfallSoundCatalogBuilder.Build(archive, [new(106, "audio.melee.dagger.swing"), new(106, "audio.melee.hit.1")]));
        Assert.Throws<ArgumentException>(() => DaggerfallSoundCatalogBuilder.Build(archive, [new(106, "audio.melee.hit.1"), new(108, "audio.melee.hit.1")]));

        // Ordinal five is the record the archive carries no samples for, so an admission of it would
        // claim an artifact that no producer can emit; the catalog states it unsupported instead.
        InvalidOperationException unsupported = Assert.Throws<InvalidOperationException>(
            () => DaggerfallSoundCatalogBuilder.Build(archive, [new(5, "audio.melee.hit.1")]));
        Assert.Contains("no sample bytes", unsupported.Message, StringComparison.Ordinal);
    }

    /// <summary>The original melee/death closure, stated independently of the producer's growing reference set.</summary>
    private static IReadOnlyList<DaggerfallSoundAdmission> Admissions() =>
    [
        new(106, "audio.melee.dagger.swing"),
        new(108, "audio.melee.hit.1"),
        new(109, "audio.melee.hit.2"),
        new(110, "audio.melee.hit.3"),
        new(111, "audio.melee.hit.4"),
        new(112, "audio.melee.hit.5"),
        new(405, "audio.player.death"),
    ];

    [CorpusFact]
    public void Every_quest_sound_resolves_its_numeric_id_in_the_shared_publication()
    {
        string pack = Path.Combine(TestData.RepositoryRoot, "content/worldrpg/packs/daggerfall.quests");
        using var payload = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(pack, "payload.json")));
        var sounds = payload.RootElement.GetProperty("questTables").GetProperty("sounds").EnumerateArray()
            .ToDictionary(row => row.GetProperty("name").GetString()!, row => row.GetProperty("id").GetUInt32(), StringComparer.OrdinalIgnoreCase);
        var publication = PublishFromCorpus();
        var requested = new HashSet<uint>();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(pack, "quests"), "*.json"))
        {
            using var quest = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(file));
            if (!quest.RootElement.TryGetProperty("waits", out var waits)) continue;
            foreach (var wait in waits.EnumerateArray())
            {
                if (!wait.TryGetProperty("actions", out var actions)) continue;
                foreach (var action in actions.EnumerateArray())
                {
                    if (!action.TryGetProperty("kind", out var kind)
                        || !string.Equals(kind.GetString(), "play-sound", StringComparison.OrdinalIgnoreCase)
                        || !action.TryGetProperty("targets", out var targets)
                        || targets.GetArrayLength() == 0)
                        continue;
                    string soundName = targets[0].GetString()!;
                    Assert.True(sounds.TryGetValue(soundName, out uint numericId), $"Unknown quest sound {soundName}");
                    requested.Add(numericId);
                    Assert.Single(publication.Audio, clip => clip.SourceNumericId == numericId);
                }
            }
        }
        Assert.Contains(386U, requested);
        Assert.Equal(455, Assert.Single(publication.Audio, clip => clip.SourceNumericId == 386).SourceRecordOrdinal);
        var archive = RepositoryArchive();
        Assert.Equal(Enumerable.Range(0, archive.Count).Where(index => !archive.GetClip(index).PcmUnsigned8.IsEmpty),
            publication.Audio.Select(clip => clip.SourceRecordOrdinal).Order());
    }

    private static SoundArchive RepositoryArchive() => SoundArchive.Parse(File.ReadAllBytes(TestData.Corpus("DAGGER.SND")), Arena2ClassicMediaPublication.DaggerSoundSourcePath);

    private static Arena2ClassicMediaPublication PublishFromCorpus() => Arena2ClassicMediaPublication.Create(new(
        Read("WEAPON01.CIF"), Read("WEAPON02.CIF"), Read("WEAPON04.CIF"), Read("WEAPON05.CIF"), Read("WEAPON06.CIF"),
        Read("WEAPON07.CIF"), Read("WEAPON08.CIF"), Read("WEAPON09.CIF"), Read("WEAPON10.CIF"),
        Read("ART_PAL.COL"), Read("TEXTURE.380"), Read("PAL.PAL"), Read("DAGGER.SND"),
        Read("MAIN00I0.IMG"), Read("MAIN03I0.IMG"), Read("MAIN04I0.IMG"), Read("MAIN05I0.IMG"),
        Read("INVE00I0.IMG"), Read("INFO00I0.IMG"), Read("DIE_00I0.IMG"),
        Read("CHGN00I0.IMG"), Read("PICK02I0.IMG"), Read("PICK03I0.IMG"), Read("PRIS00I0.IMG"), Read("TITL00I0.IMG"),
        Read("BOOK00I0.IMG"), Read("REST00I0.IMG"), Read("SHOP00I0.IMG"), Read("GILD00I0.IMG"), Read("BANK00I0.IMG"),
        Read("REST01I0.IMG"), Read("REST02I0.IMG"), Read("INVE08I0.IMG"), Read("INVE10I0.IMG"), Read("INVE11I0.IMG"),
        Read("INVE12I0.IMG"), Read("INVE14I0.IMG"), Read("GILD01I0.IMG"), Read("ICON00I0.IMG"), Read("MASK04I0.IMG"),
        Read("TEXTURE.216"), Read("WEAPON00.CIF"), Read("WEAPON03.CIF"), Read("WEAPON11.CIF"), [], Read("FMAP_PAL.COL"), Read("MAP.PAL"), [], Read("TEXTURE.205"),
        Read("TEXTURE.375"), Read("TEXTURE.376"), Read("TEXTURE.377"), Read("TEXTURE.378"), Read("TEXTURE.379"), Read("TEXTURE.434"),
        Read("FIRE00C6.CIF"), Read("FRST00C6.CIF"), Read("POIS00C6.CIF"), Read("SHOK00C6.CIF"), Read("MJIC00C6.CIF")));

    private static byte[] Read(string name) => File.ReadAllBytes(TestData.Corpus(name));

    private static void AssertWave(ReadOnlySpan<byte> wave)
    {
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wave[..4]));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wave.Slice(8, 4)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(wave.Slice(20, 2)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(wave.Slice(22, 2)));
        Assert.Equal(SoundArchive.SampleRate, BinaryPrimitives.ReadUInt32LittleEndian(wave.Slice(24, 4)));
        Assert.Equal(8, BinaryPrimitives.ReadUInt16LittleEndian(wave.Slice(34, 2)));
        Assert.Equal("data", Encoding.ASCII.GetString(wave.Slice(36, 4)));
    }
}
