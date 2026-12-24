using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>What a test puts in a holder or moves between two, without the rule that would do it in play.</summary>
internal static class TestContainers
{
    internal static void Move(this DaggerfallContainers containers, EntityId from, EntityId to, DaggerfallContainerSelection selection)
    {
        using DaggerfallContainerEdit edit = containers.Edit();
        edit.Move(new DaggerfallContainer(from), new DaggerfallContainer(to), selection);
        Assert.True(edit.Publish(), $"The move was refused: {edit.Refusal}.");
    }

    internal static DaggerfallNewItem Gold(string stack, ulong quantity) =>
        new(DaggerfallItemInstanceMetadata.Default(TestPayload.Definitions.RequireItem(new("gold-piece")), DaggerfallItemOwner.Player), InventoryStackId.Parse(stack), quantity);
}
