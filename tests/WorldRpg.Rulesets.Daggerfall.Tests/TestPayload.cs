using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// The one parsed copy of the base definitions that facts share. They are read from two payloads: the
/// authored daggerfall.base payload and the imported payload a real import packed into the data container,
/// with each location's detail and the terrain samples read from that container when first used. Parsing
/// the payloads inside every fact — as the suite used to, hundreds of times per run — cost far more than the
/// assertions did. The parsed value is immutable once read (a location's detail is read once and kept for
/// its next use), which is what makes sharing it across parallel test classes safe; a fact that deliberately
/// reads tampered bytes still reads its own.
/// </summary>
internal static class TestPayload
{
    private static readonly SharedFixture<DaggerfallData> SharedData = new(() => TestSessions.Data(TestSessions.StagedContent(TestData.RepositoryRoot, out _)));
    private static readonly SharedFixture<DaggerfallDefinitions> Shared = new(() =>
    {
        DaggerfallDefinitions defs = DaggerfallBaseContent.Read(Combined.Value, Data)
            .WithLocationOverrides(LocationOverrides())
            .WithQuestSources(DaggerfallQuestContent.Read([QuestPack()]));
        return defs.WithPeople(DaggerfallPeopleContent.Read(PeoplePack(), defs.Factions, defs.Vocabulary, defs.Items, defs.ActorCatalog));
    });
    private static readonly SharedFixture<byte[]> Combined = new(() => DaggerfallBaseContent.Combine(
        DaggerfallBaseContent.FilesFromDisk("daggerfall.base", TestData.PackPayload("daggerfall.base")), TestContentFiles.Read(PayloadPath("daggerfall.imported.json"))));

    /// <summary>The locations the base pack lays out anew, read from its payload and the baked files beside it as the ruleset reads them.</summary>
    internal static DaggerfallLocationOverrides LocationOverrides()
    {
        string payload = TestData.PackPayload("daggerfall.base");
        string folder = Path.Combine(Path.GetDirectoryName(payload)!, DaggerfallLocationOverrides.Folder);
        Dictionary<string, ReadOnlyMemory<byte>> files = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(
                path => Path.GetRelativePath(folder, path).Replace('\\', '/'), path => (ReadOnlyMemory<byte>)File.ReadAllBytes(path), StringComparer.Ordinal)
            : [];
        return DaggerfallLocationOverrides.Read(DaggerfallBaseContent.AssembleAuthored(DaggerfallBaseContent.FilesFromDisk("daggerfall.base", payload)),
            files, DaggerfallLocationOverrides.Folder);
    }

    /// <summary>The parsed base definitions.</summary>
    internal static DaggerfallDefinitions Definitions => Shared.Value;

    /// <summary>The data container a real import packed, as the definitions read their location details and terrain samples from it.</summary>
    internal static DaggerfallData Data => SharedData.Value;

    /// <summary>
    /// The authored and imported sections joined as the ruleset joins them, each section's bytes as its
    /// file carries them, for the facts that tamper with a section or hand the bytes to a reader.
    /// </summary>
    internal static byte[] CombinedBytes => (byte[])Combined.Value.Clone();

    /// <summary>The joined sections as text.</summary>
    internal static string CombinedText => System.Text.Encoding.UTF8.GetString(Combined.Value);

    /// <summary>Whether the joined payload carries this text.</summary>
    internal static bool Contains(string text) =>
        Combined.Value.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(text)) >= 0;

    /// <summary>
    /// The joined payload with every occurrence of each edit's text replaced, edit by edit, exactly as an
    /// ordinal string replace would leave it. The edit runs on the UTF-8 bytes: decoding the whole payload
    /// to a string and encoding it back costs gigabytes per fact, which parallel facts cannot afford.
    /// </summary>
    internal static byte[] Replaced(params (string Before, string After)[] edits)
    {
        byte[] current = Combined.Value;
        foreach ((string before, string after) in edits)
            current = ReplaceAll(current, System.Text.Encoding.UTF8.GetBytes(before), System.Text.Encoding.UTF8.GetBytes(after));
        return ReferenceEquals(current, Combined.Value) ? (byte[])current.Clone() : current;
    }

    private static byte[] ReplaceAll(byte[] source, byte[] before, byte[] after)
    {
        if (before.Length == 0) throw new ArgumentException("An edit must name the text it replaces.", nameof(before));
        List<int> found = [];
        for (int from = 0, index; (index = source.AsSpan(from).IndexOf(before)) >= 0; from += index + before.Length)
            found.Add(from + index);
        if (found.Count == 0) return source;
        byte[] result = new byte[source.Length + found.Count * (after.Length - before.Length)];
        int read = 0, write = 0;
        foreach (int index in found)
        {
            source.AsSpan(read, index - read).CopyTo(result.AsSpan(write));
            write += index - read;
            after.CopyTo(result.AsSpan(write));
            write += after.Length;
            read = index + before.Length;
        }
        source.AsSpan(read).CopyTo(result.AsSpan(write));
        return result;
    }

    /// <summary>
    /// The named top-level sections of the joined payload, parsed alone, for a fact that edits them.
    /// Parsing the whole joined payload into a node tree costs gigabytes; a fact that changes one
    /// section reads only that section and hands the result to <see cref="Splice"/>.
    /// </summary>
    internal static System.Text.Json.Nodes.JsonObject Sections(params string[] names)
    {
        System.Text.Json.Nodes.JsonObject root = new();
        foreach ((string name, int start, int end) in SectionRanges(Combined.Value))
            if (names.Contains(name, StringComparer.Ordinal))
                root[name] = System.Text.Json.Nodes.JsonNode.Parse(Combined.Value.AsSpan(start, end - start));
        foreach (string name in names)
            if (!root.ContainsKey(name)) throw new ArgumentException($"The joined payload has no section '{name}'.", nameof(names));
        return root;
    }

    /// <summary>The joined payload with the given sections replaced by the edited ones from <see cref="Sections"/>.</summary>
    internal static byte[] Splice(System.Text.Json.Nodes.JsonObject sections)
    {
        byte[] combined = Combined.Value;
        // The result is allocated once at its exact size: a growable stream and its copy would hold two
        // payload-sized arrays at once.
        List<(int Start, int End, byte[] Replacement)> edits = [];
        foreach ((string name, int start, int end) in SectionRanges(combined))
            if (sections.TryGetPropertyValue(name, out System.Text.Json.Nodes.JsonNode? value))
                edits.Add((start, end, System.Text.Encoding.UTF8.GetBytes(value?.ToJsonString() ?? "null")));
        HashSet<string> present = [.. SectionRanges(combined).Select(range => range.Name)];
        if (sections.Select(property => property.Key).FirstOrDefault(name => !present.Contains(name)) is { } added)
            throw new ArgumentException($"Section '{added}' is not in the joined payload; splicing replaces sections, it does not add them.", nameof(sections));
        byte[] result = new byte[combined.Length + edits.Sum(edit => edit.Replacement.Length - (edit.End - edit.Start))];
        int read = 0, write = 0;
        foreach ((int start, int end, byte[] replacement) in edits)
        {
            combined.AsSpan(read, start - read).CopyTo(result.AsSpan(write));
            write += start - read;
            replacement.CopyTo(result.AsSpan(write));
            write += replacement.Length;
            read = end;
        }
        combined.AsSpan(read).CopyTo(result.AsSpan(write));
        return result;
    }

    private static readonly SharedFixture<DaggerfallQuestAdmission> SharedQuestAdmission = new(() => DaggerfallQuestContent.Admit(Definitions.QuestSources, DaggerfallWorldsQuestBinder.ValidateAndCheck));

    /// <summary>Whether each classic quest runs and which are withheld, as the ruleset admits them.</summary>
    internal static DaggerfallQuestAdmission QuestAdmission => SharedQuestAdmission.Value;

    /// <summary>The classic quests pack, as the ruleset reads it from the checkout's tracked content.</summary>
    internal static DaggerfallQuestPackFiles QuestPack() => new("daggerfall.quests", TestContentFiles.Read(TestData.PackPayload("daggerfall.quests")),
        [.. Directory.EnumerateFiles(System.IO.Path.Combine(QuestPackFolder, DaggerfallQuestContent.RecordsFolder), "*.json").Order(StringComparer.Ordinal)
            .Select(file => new DaggerfallQuestRecordFile(System.IO.Path.GetRelativePath(QuestPackFolder, file), TestContentFiles.Read(file)))]);

    private static string QuestPackFolder => System.IO.Path.GetDirectoryName(TestData.PackPayload("daggerfall.quests"))!;

    /// <summary>The owned people pack (blocks and barks), as the ruleset reads it from the checkout's tracked content.</summary>
    internal static DaggerfallPeoplePackFiles PeoplePack()
    {
        string folder = System.IO.Path.GetDirectoryName(TestData.PackPayload("daggerfall.people"))!;
        string hostilityBarksPath = System.IO.Path.Combine(folder, DaggerfallHostilityBarkCatalog.ManifestRelativePath);
        return new(
            "daggerfall.people",
            TestContentFiles.Read(TestData.PackPayload("daggerfall.people")),
            CastBytes: null,
            SpawnersBytes: null,
            [.. Directory.EnumerateFiles(System.IO.Path.Combine(folder, DaggerfallPeopleContent.BlocksFolder), "*.json").Order(StringComparer.Ordinal)
                .Select(file => new DaggerfallPeopleBlockFile(System.IO.Path.GetRelativePath(folder, file), TestContentFiles.Read(file)))],
            ArchetypesBytes: null,
            BarksBytes: TestContentFiles.Read(System.IO.Path.Combine(folder, DaggerfallPeopleContent.BarksFile)),
            HostilityBarksBytes: File.Exists(hostilityBarksPath) ? TestContentFiles.Read(hostilityBarksPath) : null);
    }

    /// <summary>The classic quest records, parsed afresh for a fact that edits or adds some.</summary>
    internal static System.Text.Json.Nodes.JsonArray QuestRecords() =>
        [.. QuestPack().Records.Select(file => System.Text.Json.Nodes.JsonNode.Parse(file.Bytes.Span))];

    /// <summary>
    /// The shared base definitions with the classic quests pack's records replaced by <paramref name="records"/>, read
    /// through the ruleset's own quests reader, so an edited or added record is read as a pack would carry it.
    /// </summary>
    internal static DaggerfallDefinitions WithQuests(System.Text.Json.Nodes.JsonArray records) =>
        Definitions.WithQuestSources(DaggerfallQuestContent.Read([QuestPack() with
        {
            Records = [.. records.Select((record, index) => new DaggerfallQuestRecordFile($"quests/{index}.json", System.Text.Encoding.UTF8.GetBytes(record!.ToJsonString())))],
        }]));

    /// <summary>
    /// The shared base definitions with the text section, and the sections whose keys resolve through it,
    /// replaced by the edited ones from <see cref="Sections"/>; one the edit does not carry keeps the
    /// joined payload's bytes. The ruleset reads them through its own text reader and key checks against
    /// the admitted base, so a fact that only edits text reads those few megabytes instead of splicing
    /// and re-reading the whole payload.
    /// </summary>
    internal static DaggerfallDefinitions WithTextSections(System.Text.Json.Nodes.JsonObject sections) =>
        DaggerfallBaseContent.ReadTextSections(Definitions, SectionDocument(DaggerfallBaseContent.TextSectionNames, "text-keyed", sections));

    /// <summary>
    /// A document of the joined payload's sections among <paramref name="names"/>, each edited one taken
    /// from <paramref name="sections"/> and every other kept as its bytes.
    /// </summary>
    private static ReadOnlyMemory<byte> SectionDocument(IReadOnlyList<string> names, string family, System.Text.Json.Nodes.JsonObject sections)
    {
        byte[] combined = Combined.Value;
        List<(string Name, int Start, int End)> carried = [.. SectionRanges(combined)
            .Where(range => names.Contains(range.Name, StringComparer.Ordinal))];
        if (sections.Select(property => property.Key).FirstOrDefault(name => !carried.Any(range => range.Name == name)) is { } other)
            throw new ArgumentException($"Section '{other}' is not a {family} section of the joined payload; splice it and read the whole payload instead.", nameof(sections));
        System.Buffers.ArrayBufferWriter<byte> buffer = new();
        using (System.Text.Json.Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            foreach ((string name, int start, int end) in carried)
            {
                writer.WritePropertyName(name);
                if (sections.TryGetPropertyValue(name, out System.Text.Json.Nodes.JsonNode? edited))
                {
                    if (edited is null) writer.WriteNullValue();
                    else edited.WriteTo(writer);
                }
                else writer.WriteRawValue(combined.AsSpan(start, end - start), skipInputValidation: true);
            }
            writer.WriteEndObject();
        }
        return buffer.WrittenMemory;
    }

    /// <summary>
    /// The joined payload with one top-level section omitted, property and separating comma included, so
    /// a fact about a missing section reads a document that truly lacks the property. Every other byte is
    /// kept; nothing is parsed into a tree.
    /// </summary>
    internal static byte[] Without(string name)
    {
        byte[] combined = Combined.Value;
        System.Text.Json.Utf8JsonReader reader = new(combined);
        if (!reader.Read() || reader.TokenType != System.Text.Json.JsonTokenType.StartObject)
            throw new InvalidOperationException("The joined payload is not a JSON object.");
        while (reader.Read() && reader.TokenType == System.Text.Json.JsonTokenType.PropertyName)
        {
            int start = checked((int)reader.TokenStartIndex);
            bool match = reader.ValueTextEquals(name);
            reader.Read();
            reader.Skip();
            int end = checked((int)reader.BytesConsumed);
            if (!match) continue;
            int next = end;
            while (next < combined.Length && combined[next] is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t') next++;
            if (next < combined.Length && combined[next] == (byte)',')
                end = next + 1;
            else
            {
                int previous = start - 1;
                while (previous > 0 && combined[previous] is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t') previous--;
                if (combined[previous] == (byte)',') start = previous;
            }
            byte[] result = new byte[combined.Length - (end - start)];
            combined.AsSpan(0, start).CopyTo(result);
            combined.AsSpan(end).CopyTo(result.AsSpan(start));
            return result;
        }
        throw new ArgumentException($"The joined payload has no section '{name}'.", nameof(name));
    }

    private static IEnumerable<(string Name, int Start, int End)> SectionRanges(byte[] combined)
    {
        List<(string, int, int)> ranges = [];
        System.Text.Json.Utf8JsonReader reader = new(combined);
        if (!reader.Read() || reader.TokenType != System.Text.Json.JsonTokenType.StartObject)
            throw new InvalidOperationException("The joined payload is not a JSON object.");
        while (reader.Read() && reader.TokenType == System.Text.Json.JsonTokenType.PropertyName)
        {
            string name = reader.GetString()!;
            reader.Read();
            int start = checked((int)reader.TokenStartIndex);
            reader.Skip();
            ranges.Add((name, start, checked((int)reader.BytesConsumed)));
        }
        return ranges;
    }

    private static string PayloadPath(string file) => System.IO.Path.Combine(TestData.RepositoryRoot, "content", "worldrpg", "payloads", file);
}
