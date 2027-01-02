using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Trading;
using WorldRpg.Kit.Inventory;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Guilds;
using WorldRpg.Rulesets.Daggerfall.Modules.Transport;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall;

internal sealed record DaggerfallPotionIngredientView(int Template, string Name, ulong Quantity);
internal sealed record DaggerfallPotionRecipeView(int Key, string Name, int[] Ingredients, bool Available);
internal sealed record DaggerfallPotionMakingResult(bool Accepted, string Outcome, int? Recipe = null);
internal sealed record DaggerfallPotionMakerView(string Revision, string Provider, bool Eligible,
    DaggerfallPotionIngredientView[] Ingredients, DaggerfallPotionRecipeView[] Recipes);

/// <summary>
/// The Mages Guild's potion maker: recipe and ingredient policy over the player's and wagon's real
/// Engine inventories. A guild service, so Economy's, as skill training is.
/// </summary>
internal sealed class DaggerfallPotionMaking(DaggerfallDefinitions definitions, DaggerfallNpcRegistry npcs,
    DaggerfallConcreteGuildServiceRuntime guildServices, MechanicsInventoryCoordinator inventory,
    DaggerfallContainers containers, DaggerfallWagonStorage wagon, DaggerfallItemInstances instances,
    IRandomService random, Func<DaggerfallCalendar> calendar)
{
    /// <summary>How many ingredients one mix takes, as the classic potion maker allows.</summary>
    internal const int MinimumIngredients = 1;
    internal const int MaximumIngredients = 8;

    private sealed record Ingredient(Larder From, InventoryStack Stack, int Template);

    /// <summary>A pack or wagon as something to brew from: it gives up only ingredients, and no enchanted ones.</summary>
    private sealed class Larder(EntityId owner, DaggerfallItemOwner itemOwner, DaggerfallPotionMaking maker) : DaggerfallContainer(owner)
    {
        public override IEnumerable<InventoryStack> EmptyOrder(InventoryView contents) => contents.Stacks
            .Where(stack => maker.Template(stack.Definition) is { IsIngredient: true } && !maker.Metadata(itemOwner, stack.Id).HasEnchantment)
            .OrderBy(stack => stack.Id.Value, StringComparer.Ordinal);
    }

    internal bool CanUse(DaggerfallServiceProvider provider)
    {
        DaggerfallNpc npc;
        try { npc = npcs.Require(provider.NpcId); }
        catch (InvalidOperationException) { return false; }
        var guild = DaggerfallConcreteGuildCatalog.All.FirstOrDefault(guild => guild.TryGetService(DaggerfallConcreteGuildService.MakePotions, out var service)
            && service.ProviderFactionId == npc.Appearance.FactionId);
        return guild is not null && guildServices.Evaluate(guild.FactionId, DaggerfallConcreteGuildService.MakePotions,
            checked((int)calendar().DayNumber), new(provider)).CanUse;
    }

    private DaggerfallItemTemplateDefinition? Template(ItemDefinitionId item) => definitions.RequireItem(new(item.Value)).Template;

    private DaggerfallItemInstanceMetadata Metadata(DaggerfallItemOwner owner, InventoryStackId stack) => instances.RequireStack(owner, stack);

    private IEnumerable<Larder> Larders()
    {
        yield return new(inventory.Component.Owner, DaggerfallItemOwner.Player, this);
        if (wagon.Current is { } current) yield return new(current.Owner, DaggerfallItemOwner.Wagon(current.Id), this);
    }

    private IEnumerable<Ingredient> Ingredients() => Larders().SelectMany(larder => larder.EmptyOrder(containers.Read(larder.Owner))
        .Select(stack => new Ingredient(larder, stack, Template(stack.Definition)!.Index)));

    internal DaggerfallPotionIngredientView[] ReadIngredients() => [.. Ingredients().GroupBy(value => value.Template)
        .Select(group => new DaggerfallPotionIngredientView(group.Key, definitions.ItemTemplateCatalog.Templates[group.Key].Name,
            group.Aggregate(0UL, (total, value) => checked(total + value.Stack.Quantity))))
        .OrderBy(value => value.Name, StringComparer.Ordinal)];

    /// <summary>Builds a Rusty Worlds <see cref="Recipe"/> describing <paramref name="recipe"/>'s ingredient inputs and potion output (DEC-14).</summary>
    internal Recipe ToWorldsRecipe(DaggerfallPotionRecipeDefinition recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        RecipeInput[] inputs =
        [
            .. recipe.Ingredients.Select(ing => new RecipeInput(
                ItemDefinitionId.Parse($"template-{ing.Template}"),
                checked((ulong)Math.Max(1, ing.Count)))),
        ];
        RecipeOutput[] outputs = [new RecipeOutput(ItemDefinitionId.Parse("template-272"), 1UL)];
        return new Recipe($"potion:{recipe.Key}", inputs, outputs);
    }

    internal DaggerfallPotionRecipeView[] ReadRecipes()
    {
        var keys = new HashSet<int>();
        foreach (var larder in Larders())
            foreach (var item in containers.Read(larder.Owner).UniqueItems)
            {
                var metadata = instances.RequireUnique(containers.Entities.IdentityOf(item.Entity).Value);
                if (Template(item.Definition)?.Index == 278 && metadata.PotionRecipeKey is int recipe) keys.Add(recipe);
            }
        var available = ReadIngredients().ToDictionary(value => $"template-{value.Template}", value => value.Quantity, StringComparer.Ordinal);
        return [.. keys.Select(key => definitions.Magic.PotionRecipes[key]).OrderBy(recipe => recipe.Name, StringComparer.Ordinal)
            .Select(recipe =>
            {
                Recipe worldsRecipe = ToWorldsRecipe(recipe);
                bool canBrew = worldsRecipe.Inputs.All(input => available.GetValueOrDefault(input.Item.Value) >= input.Quantity);
                return new DaggerfallPotionRecipeView(recipe.Key, recipe.Name,
                    [.. recipe.Ingredients.SelectMany(value => Enumerable.Repeat(value.Template, value.Count))],
                    canBrew);
            })];
    }

    internal DaggerfallPotionMakingResult Mix(DaggerfallServiceProvider provider, int[] selected)
    {
        if (!CanUse(provider)) return new(false, "ProviderUnavailable");
        if (selected is null || selected.Length < MinimumIngredients || selected.Length > MaximumIngredients) return new(false, "InvalidIngredients");
        Ingredient[] ingredients = [.. Ingredients()];
        // An unsuccessful mixture still uses the ingredients, as in the source maker.
        using DaggerfallContainerEdit edit = containers.Edit();
        foreach (var group in selected.GroupBy(value => value))
        {
            ulong remaining = (ulong)group.Count();
            foreach (Ingredient ingredient in ingredients.Where(value => value.Template == group.Key))
            {
                ulong quantity = Math.Min(remaining, ingredient.Stack.Quantity);
                if (quantity == 0) break;
                edit.Use(ingredient.From, ingredient.Stack.Definition, quantity);
                remaining -= quantity;
            }
            if (remaining != 0) return new(false, "InsufficientIngredients");
        }
        var recipe = definitions.Magic.PotionRecipes.Values.SingleOrDefault(value => value.Match(selected).Matches);
        try
        {
            if (recipe is not null) edit.Add(inventory.Component.Owner, Brew(recipe), join: true);
            if (!edit.Publish()) throw new InvalidOperationException($"The mixture could not be made: {edit.Refusal}.");
        }
        catch (MechanicsException failure) when (failure.Reason == MechanicsRefusal.Capacity)
        { return new(false, "Capacity"); }
        return new(true, recipe is null ? "MixtureFailed" : "PotionMade", recipe?.Key);
    }

    /// <summary>
    /// One potion of a recipe. The donor adds it to an existing stack of the same recipe (ItemCollection.AddItem /
    /// FindExistingStack); a recipe's own stack holds new ones.
    /// </summary>
    private DaggerfallNewItem Brew(DaggerfallPotionRecipeDefinition recipe)
    {
        InventoryStackId own = InventoryStackId.Parse($"daggerfall.potion.made.{recipe.Key}");
        DaggerfallCreatedItem potion = new DaggerfallItemFactory(definitions, random)
            .Create(new("UselessItems1", own.Value, DaggerfallItemOwner.Player, Quantity: 1, TemplateIndex: 83, PotionRecipeKey: recipe.Key));
        foreach (InventoryStack stack in containers.Read(inventory.Component.Owner).Stacks.Where(stack => stack.Definition.Value == potion.Item.Value))
            if (Metadata(DaggerfallItemOwner.Player, stack.Id) is { HasEnchantment: false } held && held.PotionRecipeKey == recipe.Key)
                return new(held, stack.Id, 1);
        return new(potion.Metadata, own, 1);
    }
}
