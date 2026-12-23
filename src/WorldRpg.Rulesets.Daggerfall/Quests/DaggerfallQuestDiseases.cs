using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>A quest giving the player a disease or curing one, by the quest sources' disease ids.</summary>
internal sealed class DaggerfallQuestDiseases(DaggerfallDefinitions definitions, DaggerfallDiseases diseases, DaggerfallEffectLifecycle effects, long player)
{
    // Quests-Diseases numeric IDs are source identities, not the runtime enum's ordering.
    private static readonly DaggerfallClassicDisease[] QuestDiseases = [
        DaggerfallClassicDisease.WitchesPox, DaggerfallClassicDisease.Plague, DaggerfallClassicDisease.YellowFever,
        DaggerfallClassicDisease.StomachRot, DaggerfallClassicDisease.Consumption, DaggerfallClassicDisease.BrainFever,
        DaggerfallClassicDisease.SwampRot, DaggerfallClassicDisease.CalironsCurse, DaggerfallClassicDisease.Cholera,
        DaggerfallClassicDisease.Leprosy, DaggerfallClassicDisease.WoundRot, DaggerfallClassicDisease.RedDeath,
        DaggerfallClassicDisease.BloodRot, DaggerfallClassicDisease.TyphoidFever, DaggerfallClassicDisease.Dementia,
        DaggerfallClassicDisease.Chrondiasis, DaggerfallClassicDisease.WizardFever];

    /// <summary>Whether the quest sources name this disease with an id the game knows.</summary>
    internal bool Knows(string name) => Named(definitions, name) is not null;

    /// <summary>The disease the quest sources name, or null when they name none the game knows.</summary>
    internal static DaggerfallClassicDisease? Named(DaggerfallDefinitions definitions, string name) =>
        definitions.QuestSources.Tables.Diseases.Lookup.TryGetValue(name, out int id) && id >= 0 && id < QuestDiseases.Length
            ? QuestDiseases[id] : null;

    /// <summary>
    /// What the player calls each disease ("Caliron's Curse"), by the effect it acts as: the quest sources' disease
    /// table is the one list of their names, which writes a space as an underscore. A disease's first row is its name
    /// and any other an alias.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> Names(DaggerfallDefinitions definitions) =>
        definitions.QuestSources.Tables.Diseases.Rows.Where(row => row.Id >= 0 && row.Id < QuestDiseases.Length).DistinctBy(row => row.Id)
            .ToDictionary(row => DaggerfallDiseasePolicy.EffectKey(QuestDiseases[row.Id]), row => row.Name.Replace('_', ' '), StringComparer.Ordinal);

    internal void Apply(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation)
    {
        string name = operation.Targets.Single();
        var disease = Named(definitions, name)
            ?? throw new NotSupportedException($"Quest disease '{name}' has no admitted disease identity.");
        if (operation.Kind == DaggerfallQuestTaskOperationKind.CurePcDisease) { diseases.Cure(disease); return; }
        // Source quest exposure bypasses saving throws, while the disease owner retains level-one immunity.
        string prefix = $"quest:{instance.InstanceId}:disease:{operation.SourceLine}";
        int occurrence = 0;
        while (effects.Active.Any(effect => effect.Context.Instance.Value == $"{prefix}:{occurrence}")) occurrence++;
        diseases.Inflict(new($"{prefix}:{occurrence}", instance.SourceFile, null,
            player, [disease], BypassSavingThrows: true));
    }
}
