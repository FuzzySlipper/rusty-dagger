using System.Collections.ObjectModel;

namespace WorldRpg.Rulesets.Daggerfall.Content;

/// <summary>Whether a quest record may run, as the quests reader decides it at load.</summary>
internal enum DaggerfallQuestDisposition
{
    /// <summary>The record is the one source its name resolves to.</summary>
    Compiled,
    /// <summary>The record's diagnostics keep it from running, such as a name another record shares.</summary>
    Diagnosed,
}

/// <summary>One native <c>worlds-quest.v1</c> quest record: its identity, messages, and Rusty Worlds graph.</summary>
internal sealed record DaggerfallQuestSourceDefinition(
    string Name,
    string DisplayName,
    string SourceFile,
    DaggerfallQuestDisposition Disposition,
    IReadOnlyList<DaggerfallQuestMessageDefinition> Messages,
    DaggerfallWorldsQuestDocument Worlds,
    IReadOnlyList<DaggerfallQuestDiagnosticDefinition> Diagnostics,
    string? FoeCurse = null)
{
    /// <summary>Whether a source is one of the main quests whose finished instances are never tombstoned away.</summary>
    internal static bool IsProtectedMainQuest(string sourceFile)
    {
        string name = Path.GetFileNameWithoutExtension(sourceFile);
        return name.Equals("S0000999", StringComparison.OrdinalIgnoreCase)
            || name.Equals("S0000977", StringComparison.OrdinalIgnoreCase)
            || name.Equals("_BRISIEN", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>One message block: its id and lines.</summary>
internal sealed record DaggerfallQuestMessageDefinition(int Id, IReadOnlyList<string> Lines);

/// <summary>One quest diagnostic: the labelled line, its text and why the quest may not run.</summary>
internal sealed record DaggerfallQuestDiagnosticDefinition(int Line, string Text, string Reason);

internal sealed record DaggerfallQuestResourceDefinition(
    string Quest,
    string SourceFile,
    int SourceLine,
    string Kind,
    string SourceSpelling,
    string CanonicalId,
    string SourceText,
    string? TargetSourceSpelling,
    string? TargetCanonicalId,
    string? PlaceKind,
    IReadOnlyList<string> Parameters,
    DaggerfallQuestFoeOptions? Foe = null,
    DaggerfallQuestItemOptions? Item = null,
    DaggerfallQuestPersonOptions? Person = null,
    IReadOnlyList<string>? Sites = null);

internal sealed record DaggerfallQuestFoeOptions(int Count);
internal sealed record DaggerfallQuestItemOptions(bool Artifact, int? Class, int? Subclass, int? Template, int? Key, int? RangeLow, int? RangeHigh, string? UsedMessage, string? AnyInfoMessage);
internal sealed record DaggerfallQuestPersonOptions(string? Named, string? Faction, string? FactionType, string? Group, int? Face, string? Gender, string? Scope, bool AtHome, string? Office = null);
internal sealed record DaggerfallQuestUnresolvedReferenceDefinition(string Quest, string SourceFile, int SourceLine, string SourceSpelling, string CanonicalId);

/// <summary>
/// The quests the selected quests packs carry: each native <c>worlds-quest.v1</c> record by its source file,
/// the tables and catalog they resolve through, the corpora that say how each is offered, and the resource
/// declarations derived directly from each quest's <c>parts</c>.
/// </summary>
internal sealed record DaggerfallQuestSourceSet(
    IReadOnlyDictionary<string, DaggerfallQuestSourceDefinition> Quests,
    DaggerfallQuestTables Tables,
    DaggerfallQuestCatalog Catalog,
    IReadOnlyList<DaggerfallQuestCorpusDefinition> Corpora)
{
    /// <summary>No quests, for a bundle that selects no quests pack.</summary>
    internal static DaggerfallQuestSourceSet None { get; } = new(
        new ReadOnlyDictionary<string, DaggerfallQuestSourceDefinition>(new Dictionary<string, DaggerfallQuestSourceDefinition>(StringComparer.Ordinal)),
        DaggerfallQuestTables.None, new DaggerfallQuestCatalog([]), []);

    private readonly IReadOnlyList<DaggerfallQuestResourceDefinition> _resources = BuildResources(Quests.Values);

    /// <summary>Every resource declared as a <c>QuestPart</c> by a compiled record, ordered by source file and index.</summary>
    internal IReadOnlyList<DaggerfallQuestResourceDefinition> Resources => _resources;

    /// <summary>No unresolved placements exist in validated <c>worlds-quest.v1</c> records.</summary>
    internal IReadOnlyList<DaggerfallQuestUnresolvedReferenceDefinition> UnresolvedReferences => [];

    internal DaggerfallQuestSourceDefinition Resolve(string sourceFile) => Quests[sourceFile];

    private static IReadOnlyList<DaggerfallQuestResourceDefinition> BuildResources(IEnumerable<DaggerfallQuestSourceDefinition> sources)
    {
        List<DaggerfallQuestResourceDefinition> list = [];
        foreach (DaggerfallQuestSourceDefinition quest in sources
            .Where(source => source.Disposition == DaggerfallQuestDisposition.Compiled)
            .OrderBy(source => source.SourceFile, StringComparer.Ordinal))
        {
            int index = 0;
            foreach (WorldsQuestPartSpec part in quest.Worlds.Parts)
            {
                index++;
                list.Add(new DaggerfallQuestResourceDefinition(
                    Quest: quest.Name,
                    SourceFile: quest.SourceFile,
                    SourceLine: index,
                    Kind: part.Kind,
                    SourceSpelling: part.SourceSpelling,
                    CanonicalId: part.Name,
                    SourceText: $"{part.Kind} {part.SourceSpelling}",
                    TargetSourceSpelling: part.Target,
                    TargetCanonicalId: part.Target,
                    PlaceKind: part.PlaceScope,
                    Parameters: part.Parameters ?? [],
                    Foe: part.Foe,
                    Item: part.Item,
                    Person: part.Person,
                    Sites: part.Sites));
            }
        }
        return list.AsReadOnly();
    }
}

internal sealed record DaggerfallQuestCatalogRow(string Name, string Group, string? Membership,
    int MinimumRequirement, string RequirementKind, bool Adult, bool OneTime, bool Active);

internal sealed record DaggerfallQuestCatalog(IReadOnlyList<DaggerfallQuestCatalogRow> Rows);

/// <summary>One corpus: a named list of categories.</summary>
internal sealed record DaggerfallQuestCorpusDefinition(string Id, IReadOnlyList<DaggerfallQuestCategoryDefinition> Categories);

/// <summary>
/// One corpus category: how its quests are offered and which they are, in order. A category that names a catalog
/// group holds present rows of that group and activity; one that names none holds quests started by name.
/// </summary>
internal sealed record DaggerfallQuestCategoryDefinition(string Id, string Availability, IReadOnlyList<string> Names, string? CatalogGroup = null, bool Active = true);
